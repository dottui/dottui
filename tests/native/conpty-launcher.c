/* SPDX-License-Identifier: MIT */

/* Test-only Windows ConPTY launcher: the Windows counterpart of pty-launcher.c.
 *
 * Creates a pseudo-console with the host OS API (CreatePipe x2 +
 * CreatePseudoConsole) and starts the rest of its own command line, verbatim,
 * as a child attached to it through PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE. No
 * managed code is involved. The parent multiplexes the same binary
 * command/event protocol as pty-launcher.c on its own stdin/stdout.
 *
 * Envelope: 1 byte kind + little-endian uint32 payload length (max 16 MiB) +
 * payload. Kinds: 1 input, 2 resize (uint16 rows, uint16 cols, both LE),
 * 3 terminate, 16 output, 17 started, 18 child-exit (int32 LE), 19
 * mode-snapshot (UTF-8 JSON), 20 error (UTF-8 text).
 *
 * ConPTY has no termios, so a mode snapshot records the pseudo-console size
 * this launcher last applied.
 *
 * Teardown order (never varies): wait for the child -> report its exit code
 * -> "after" snapshot -> close the input pipe -> ClosePseudoConsole on a
 * worker thread while the output pipe drains to end of file (ClosePseudoConsole
 * blocks until the output is drained) -> close the output pipe.
 */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

enum {
    KIND_INPUT = 1,
    KIND_RESIZE = 2,
    KIND_TERMINATE = 3,
    KIND_OUTPUT = 16,
    KIND_STARTED = 17,
    KIND_CHILD_EXIT = 18,
    KIND_MODE_SNAPSHOT = 19,
    KIND_ERROR = 20
};

#define MAX_PAYLOAD (16u * 1024u * 1024u)

#ifndef PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE
#define PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE 0x00020016
#endif

/* Resolved at run time so the fixture builds against any SDK or MinGW headers and reports a clear
 * error, rather than failing to load, on a Windows that predates ConPTY (10 1809). */
typedef void *pseudo_console;
typedef HRESULT (WINAPI *create_pseudo_console_fn)(COORD, HANDLE, HANDLE, DWORD, pseudo_console *);
typedef HRESULT (WINAPI *resize_pseudo_console_fn)(pseudo_console, COORD);
typedef void (WINAPI *close_pseudo_console_fn)(pseudo_console);

static create_pseudo_console_fn create_pseudo_console;
static resize_pseudo_console_fn resize_pseudo_console;
static close_pseudo_console_fn close_pseudo_console;

static CRITICAL_SECTION events_lock;
static HANDLE events_out;
static HANDLE console_input_write;
static HANDLE console_output_read;
static pseudo_console console;
static HANDLE child_process;
static volatile LONG rows = 24, cols = 80;

/* Whole events are written under one lock so the reader threads never interleave envelopes. */
static void send_event(unsigned char kind, const void *payload, uint32_t len) {
    unsigned char header[5] = {
        kind,
        (unsigned char)(len & 0xFF), (unsigned char)((len >> 8) & 0xFF),
        (unsigned char)((len >> 16) & 0xFF), (unsigned char)((len >> 24) & 0xFF)
    };
    EnterCriticalSection(&events_lock);
    DWORD written;
    WriteFile(events_out, header, sizeof header, &written, NULL);
    const unsigned char *p = (const unsigned char *)payload;
    while (len > 0) {
        if (!WriteFile(events_out, p, len, &written, NULL) || written == 0) break;
        p += written;
        len -= written;
    }
    LeaveCriticalSection(&events_lock);
}

static void send_error(const char *call) {
    char text[256];
    int n = snprintf(text, sizeof text, "%s failed: Win32 error %lu", call, (unsigned long)GetLastError());
    send_event(KIND_ERROR, text, (uint32_t)n);
}

static void send_mode_snapshot(const char *phase) {
    char json[256];
    int n = snprintf(json, sizeof json, "{\"phase\":\"%s\",\"platform\":\"windows\",\"window\":{\"rows\":%ld,\"cols\":%ld}}",
        phase, (long)rows, (long)cols);
    send_event(KIND_MODE_SNAPSHOT, json, (uint32_t)n);
}

/* The child command line is this process's own command line minus its first token, passed on
 * verbatim so the caller's quoting reaches the child unchanged. The first token follows the
 * CommandLineToArgvW rule for argv[0]: quoted up to the next quote, otherwise up to whitespace. */
static wchar_t *child_command_line(void) {
    wchar_t *p = GetCommandLineW();
    if (*p == L'"') {
        p++;
        while (*p && *p != L'"') p++;
        if (*p == L'"') p++;
    } else {
        while (*p && *p != L' ' && *p != L'\t') p++;
    }
    while (*p == L' ' || *p == L'\t') p++;
    return p;
}

static DWORD WINAPI pump_output(LPVOID unused) {
    (void)unused;
    static unsigned char buffer[65536];
    DWORD read;
    while (ReadFile(console_output_read, buffer, sizeof buffer, &read, NULL) && read > 0)
        send_event(KIND_OUTPUT, buffer, read);
    return 0;
}

static int read_exact(HANDLE h, unsigned char *buffer, DWORD count) {
    while (count > 0) {
        DWORD read;
        if (!ReadFile(h, buffer, count, &read, NULL) || read == 0) return 0;
        buffer += read;
        count -= read;
    }
    return 1;
}

/* Commands from stdin. End of input, like a terminate command, ends the child. */
static DWORD WINAPI pump_commands(LPVOID unused) {
    (void)unused;
    HANDLE in = GetStdHandle(STD_INPUT_HANDLE);
    unsigned char header[5];
    while (read_exact(in, header, sizeof header)) {
        uint32_t len = (uint32_t)header[1] | ((uint32_t)header[2] << 8) | ((uint32_t)header[3] << 16) | ((uint32_t)header[4] << 24);
        if (len > MAX_PAYLOAD) {
            const char *msg = "command payload exceeds the 16 MiB envelope limit";
            send_event(KIND_ERROR, msg, (uint32_t)strlen(msg));
            break;
        }
        unsigned char *payload = len > 0 ? (unsigned char *)HeapAlloc(GetProcessHeap(), 0, len) : NULL;
        if (len > 0 && (payload == NULL || !read_exact(in, payload, len))) {
            if (payload) HeapFree(GetProcessHeap(), 0, payload);
            break;
        }
        if (header[0] == KIND_INPUT) {
            DWORD written;
            WriteFile(console_input_write, payload, len, &written, NULL);
        } else if (header[0] == KIND_RESIZE && len >= 4) {
            COORD size = { (SHORT)(payload[2] | (payload[3] << 8)), (SHORT)(payload[0] | (payload[1] << 8)) };
            if (resize_pseudo_console(console, size) >= 0) {
                InterlockedExchange(&rows, size.Y);
                InterlockedExchange(&cols, size.X);
            }
        } else if (header[0] == KIND_TERMINATE) {
            TerminateProcess(child_process, 1);
        }
        if (payload) HeapFree(GetProcessHeap(), 0, payload);
    }
    TerminateProcess(child_process, 1);
    return 0;
}

static DWORD WINAPI close_console(LPVOID unused) {
    (void)unused;
    close_pseudo_console(console);
    return 0;
}

int main(void) {
    InitializeCriticalSection(&events_lock);
    events_out = GetStdHandle(STD_OUTPUT_HANDLE);

    wchar_t *command_line = child_command_line();
    if (*command_line == 0) {
        fprintf(stderr, "usage: conpty-launcher <program> [args...]\n");
        return 2;
    }

    HMODULE kernel32 = GetModuleHandleW(L"kernel32.dll");
    create_pseudo_console = (create_pseudo_console_fn)(void *)GetProcAddress(kernel32, "CreatePseudoConsole");
    resize_pseudo_console = (resize_pseudo_console_fn)(void *)GetProcAddress(kernel32, "ResizePseudoConsole");
    close_pseudo_console = (close_pseudo_console_fn)(void *)GetProcAddress(kernel32, "ClosePseudoConsole");
    if (!create_pseudo_console || !resize_pseudo_console || !close_pseudo_console) {
        fprintf(stderr, "ConPTY is unavailable: kernel32 lacks CreatePseudoConsole (needs Windows 10 1809 or later)\n");
        return 3;
    }

    HANDLE console_input_read, console_output_write;
    if (!CreatePipe(&console_input_read, &console_input_write, NULL, 0)) { send_error("CreatePipe"); return 3; }
    if (!CreatePipe(&console_output_read, &console_output_write, NULL, 0)) { send_error("CreatePipe"); return 3; }

    COORD size = { (SHORT)cols, (SHORT)rows };
    HRESULT hr = create_pseudo_console(size, console_input_read, console_output_write, 0, &console);
    if (hr < 0) {
        char text[64];
        int n = snprintf(text, sizeof text, "CreatePseudoConsole failed: HRESULT 0x%08lx", (unsigned long)hr);
        send_event(KIND_ERROR, text, (uint32_t)n);
        return 3;
    }
    /* The pseudo-console holds its own references; ours would keep the pipes open after the child ends. */
    CloseHandle(console_input_read);
    CloseHandle(console_output_write);

    send_mode_snapshot("before");

    SIZE_T attribute_size = 0;
    InitializeProcThreadAttributeList(NULL, 1, 0, &attribute_size);
    LPPROC_THREAD_ATTRIBUTE_LIST attributes = (LPPROC_THREAD_ATTRIBUTE_LIST)HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, attribute_size);
    if (!attributes || !InitializeProcThreadAttributeList(attributes, 1, 0, &attribute_size)) { send_error("InitializeProcThreadAttributeList"); return 3; }
    if (!UpdateProcThreadAttribute(attributes, 0, PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, console, sizeof console, NULL, NULL)) {
        send_error("UpdateProcThreadAttribute");
        return 3;
    }

    STARTUPINFOEXW startup;
    memset(&startup, 0, sizeof startup);
    startup.StartupInfo.cb = sizeof startup;
    /* Without explicit (invalid) standard handles the child inherits this launcher's redirected stdio
     * and writes there instead of to the pseudo-console. */
    startup.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
    startup.StartupInfo.hStdInput = startup.StartupInfo.hStdOutput = startup.StartupInfo.hStdError = INVALID_HANDLE_VALUE;
    startup.lpAttributeList = attributes;

    size_t command_length = wcslen(command_line) + 1;
    wchar_t *mutable_command_line = (wchar_t *)HeapAlloc(GetProcessHeap(), 0, command_length * sizeof(wchar_t));
    if (!mutable_command_line) { send_error("HeapAlloc"); return 3; }
    memcpy(mutable_command_line, command_line, command_length * sizeof(wchar_t));

    PROCESS_INFORMATION process;
    if (!CreateProcessW(NULL, mutable_command_line, NULL, NULL, FALSE, EXTENDED_STARTUPINFO_PRESENT, NULL, NULL, &startup.StartupInfo, &process)) {
        send_error("CreateProcessW");
        return 3;
    }
    CloseHandle(process.hThread);
    child_process = process.hProcess;

    {
        char started[64];
        int n = snprintf(started, sizeof started, "{\"pid\":%lu}", (unsigned long)process.dwProcessId);
        send_event(KIND_STARTED, started, (uint32_t)n);
    }

    HANDLE output_thread = CreateThread(NULL, 0, pump_output, NULL, 0, NULL);
    HANDLE command_thread = CreateThread(NULL, 0, pump_commands, NULL, 0, NULL);
    if (!output_thread || !command_thread) { send_error("CreateThread"); TerminateProcess(child_process, 1); }

    WaitForSingleObject(child_process, INFINITE);
    DWORD exit_code = (DWORD)-1;
    if (!GetExitCodeProcess(child_process, &exit_code)) send_error("GetExitCodeProcess");
    {
        int32_t code = (int32_t)exit_code;
        unsigned char payload[4] = {
            (unsigned char)(code & 0xFF), (unsigned char)((code >> 8) & 0xFF),
            (unsigned char)((code >> 16) & 0xFF), (unsigned char)((code >> 24) & 0xFF)
        };
        send_event(KIND_CHILD_EXIT, payload, 4);
    }
    send_mode_snapshot("after");

    CloseHandle(console_input_write);
    HANDLE closer = CreateThread(NULL, 0, close_console, NULL, 0, NULL);
    if (output_thread && WaitForSingleObject(output_thread, 5000) != WAIT_OBJECT_0) {
        const char *msg = "output pipe did not reach end of file within 5 s of ClosePseudoConsole";
        send_event(KIND_ERROR, msg, (uint32_t)strlen(msg));
    }
    if (closer) WaitForSingleObject(closer, 5000);
    CloseHandle(console_output_read);
    DeleteProcThreadAttributeList(attributes);
    return 0;
}
