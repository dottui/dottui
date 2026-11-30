#define _XOPEN_SOURCE 700
#define _DEFAULT_SOURCE

/* Test-only Unix PTY launcher.
 *
 * Allocates a PTY master/slave pair with the host OS PTY API (POSIX
 * posix_openpt/grantpt/unlockpt/ptsname), forks only within this native
 * process, and in the child performs setsid + TIOCSCTTY + dup2(slave,0/1/2)
 * + execvp(argv[1], argv+1) -- no managed code ever runs after fork. The
 * parent never execs; it multiplexes a binary command/event protocol on its
 * own stdin/stdout against the PTY master and the child's wait status.
 *
 * Envelope: 1 byte kind + little-endian uint32 payload length (max 16 MiB) +
 * payload. Kinds: 1 input, 2 resize (uint16 rows, uint16 cols, both LE),
 * 3 terminate, 16 output, 17 started, 18 child-exit (int32 LE), 19
 * mode-snapshot (UTF-8 JSON), 20 error (UTF-8 text).
 *
 * Teardown order (never varies): reap the child (independent of master
 * EOF) -> capture the "after" termios snapshot on the retained slave fd ->
 * close that slave (and any other owned slave copies) -> drain the master
 * to EOF/EIO -> close the master. The slave is never held open while
 * waiting on master EOF.
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdint.h>
#include <unistd.h>
#include <fcntl.h>
#include <termios.h>
#include <sys/ioctl.h>
#include <sys/wait.h>
#include <sys/types.h>
#include <poll.h>
#include <signal.h>
#include <errno.h>
#include <time.h>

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

typedef struct {
    unsigned char *data;
    size_t len;
    size_t cap;
} dbuf;

static void dbuf_reserve(dbuf *b, size_t extra) {
    if (b->len + extra <= b->cap) return;
    size_t ncap = b->cap == 0 ? 4096 : b->cap;
    while (ncap < b->len + extra) ncap *= 2;
    unsigned char *grown = realloc(b->data, ncap);
    if (!grown) { fprintf(stderr, "pty-launcher: out of memory\n"); exit(97); }
    b->data = grown;
    b->cap = ncap;
}
static void dbuf_append(dbuf *b, const void *p, size_t n) {
    if (n == 0) return;
    dbuf_reserve(b, n);
    memcpy(b->data + b->len, p, n);
    b->len += n;
}
static void dbuf_consume(dbuf *b, size_t n) {
    if (n >= b->len) { b->len = 0; return; }
    memmove(b->data, b->data + n, b->len - n);
    b->len -= n;
}

static dbuf to_managed; /* pending bytes queued to write to fd 1 (events) */
static dbuf to_master;  /* pending bytes queued to write to the PTY master (input) */

static void queue_event(unsigned char kind, const void *payload, uint32_t len) {
    unsigned char hdr[5];
    hdr[0] = kind;
    hdr[1] = (unsigned char)(len & 0xFF);
    hdr[2] = (unsigned char)((len >> 8) & 0xFF);
    hdr[3] = (unsigned char)((len >> 16) & 0xFF);
    hdr[4] = (unsigned char)((len >> 24) & 0xFF);
    dbuf_append(&to_managed, hdr, 5);
    if (len) dbuf_append(&to_managed, payload, len);
}
static void queue_error(const char *msg) { queue_event(KIND_ERROR, msg, (uint32_t)strlen(msg)); }

static const char b64_table[] = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
static size_t base64_encode(const unsigned char *in, size_t inlen, char *out) {
    size_t i = 0, o = 0;
    while (i + 3 <= inlen) {
        uint32_t n = ((uint32_t)in[i] << 16) | ((uint32_t)in[i + 1] << 8) | in[i + 2];
        out[o++] = b64_table[(n >> 18) & 63];
        out[o++] = b64_table[(n >> 12) & 63];
        out[o++] = b64_table[(n >> 6) & 63];
        out[o++] = b64_table[n & 63];
        i += 3;
    }
    size_t rem = inlen - i;
    if (rem == 1) {
        uint32_t n = (uint32_t)in[i] << 16;
        out[o++] = b64_table[(n >> 18) & 63];
        out[o++] = b64_table[(n >> 12) & 63];
        out[o++] = '=';
        out[o++] = '=';
    } else if (rem == 2) {
        uint32_t n = ((uint32_t)in[i] << 16) | ((uint32_t)in[i + 1] << 8);
        out[o++] = b64_table[(n >> 18) & 63];
        out[o++] = b64_table[(n >> 12) & 63];
        out[o++] = b64_table[(n >> 6) & 63];
        out[o++] = '=';
    }
    out[o] = '\0';
    return o;
}

static long long now_ms(void) {
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (long long)ts.tv_sec * 1000 + ts.tv_nsec / 1000000;
}
static void set_cloexec(int fd) {
    int flags = fcntl(fd, F_GETFD);
    if (flags >= 0) fcntl(fd, F_SETFD, flags | FD_CLOEXEC);
}
static void set_nonblocking(int fd) {
    int flags = fcntl(fd, F_GETFL);
    if (flags >= 0) fcntl(fd, F_SETFL, flags | O_NONBLOCK);
}
static const char *platform_name(void) {
#if defined(__linux__)
    return "linux";
#elif defined(__APPLE__)
    return "darwin";
#else
    return "unix";
#endif
}

/* Snapshots termios/descriptor-flags/window-size on `fd` (the retained slave) and queues a
 * kind-19 mode-snapshot event. Never touched after the phase="after" call: the fd is closed
 * by the caller immediately afterwards per the mandated teardown order. */
static void send_snapshot_error(const char *phase, const char *call) {
    char json[512];
    int n = snprintf(json, sizeof json, "{\"phase\":\"%s\",\"platform\":\"%s\",\"error\":\"%s failed: %s\"}", phase, platform_name(), call, strerror(errno));
    queue_event(KIND_MODE_SNAPSHOT, json, (uint32_t)n);
}

static void send_mode_snapshot(int fd, const char *phase) {
    struct termios t;
    char json[4096];
    if (tcgetattr(fd, &t) != 0) { send_snapshot_error(phase, "tcgetattr"); return; }
    char b64[512];
    base64_encode((const unsigned char *)&t, sizeof t, b64);
    int getfl = fcntl(fd, F_GETFL);
    if (getfl == -1) { send_snapshot_error(phase, "fcntl(F_GETFL)"); return; }
    int getfd = fcntl(fd, F_GETFD);
    if (getfd == -1) { send_snapshot_error(phase, "fcntl(F_GETFD)"); return; }
    struct winsize ws;
    memset(&ws, 0, sizeof ws);
    if (ioctl(fd, TIOCGWINSZ, &ws) == -1) { send_snapshot_error(phase, "ioctl(TIOCGWINSZ)"); return; }
    int n = snprintf(json, sizeof json,
        "{\"phase\":\"%s\",\"platform\":\"%s\",\"termios\":\"%s\",\"descriptor\":{\"getfl\":%d,\"getfd\":%d},"
        "\"window\":{\"rows\":%d,\"cols\":%d,\"xpixel\":%d,\"ypixel\":%d}}",
        phase, platform_name(), b64, getfl, getfd, ws.ws_row, ws.ws_col, ws.ws_xpixel, ws.ws_ypixel);
    queue_event(KIND_MODE_SNAPSHOT, json, (uint32_t)n);
}

static int sigchld_pipe[2] = { -1, -1 };
static void on_sigchld(int sig) {
    (void)sig;
    unsigned char b = 1;
    ssize_t ignored = write(sigchld_pipe[1], &b, 1);
    (void)ignored;
}

int main(int argc, char **argv) {
    if (argc < 2) {
        fprintf(stderr, "usage: pty-launcher <program> [args...]\n");
        return 2;
    }

    int master = posix_openpt(O_RDWR | O_NOCTTY);
    if (master < 0) { perror("posix_openpt"); return 3; }
    if (grantpt(master) != 0) { perror("grantpt"); return 3; }
    if (unlockpt(master) != 0) { perror("unlockpt"); return 3; }
    char *slave_name = ptsname(master);
    if (!slave_name) { perror("ptsname"); return 3; }
    char slave_path[256];
    strncpy(slave_path, slave_name, sizeof slave_path - 1);
    slave_path[sizeof slave_path - 1] = '\0';

    /* One slave fd is handed to the child (dup2'd onto 0/1/2, then closed here in the
     * parent); a second, independent slave fd is retained solely so the parent can
     * tcgetattr the pty's terminal state before the child starts and after it exits,
     * without ever needing to reach into the child's own fd table. */
    int slave_for_child = open(slave_path, O_RDWR);
    if (slave_for_child < 0) { perror("open slave (child)"); return 3; }
    int slave_retained = open(slave_path, O_RDWR);
    if (slave_retained < 0) { perror("open slave (retained)"); return 3; }

    set_cloexec(master);
    set_cloexec(slave_retained);

    struct winsize initial_ws;
    memset(&initial_ws, 0, sizeof initial_ws);
    initial_ws.ws_row = 24;
    initial_ws.ws_col = 80;
    ioctl(master, TIOCSWINSZ, &initial_ws);

    send_mode_snapshot(slave_retained, "before");

    if (pipe(sigchld_pipe) != 0) { perror("pipe"); return 3; }
    set_cloexec(sigchld_pipe[0]);
    set_cloexec(sigchld_pipe[1]);
    set_nonblocking(sigchld_pipe[0]);
    set_nonblocking(sigchld_pipe[1]);

    struct sigaction sa;
    memset(&sa, 0, sizeof sa);
    sa.sa_handler = on_sigchld;
    sigemptyset(&sa.sa_mask);
    sa.sa_flags = SA_RESTART | SA_NOCLDSTOP;
    sigaction(SIGCHLD, &sa, NULL);
    signal(SIGPIPE, SIG_IGN);

    pid_t child = fork();
    if (child < 0) { perror("fork"); return 3; }

    if (child == 0) {
        /* Child: only setsid/controlling-tty/dup2/exec. No managed code runs here. */
        setsid();
        if (ioctl(slave_for_child, TIOCSCTTY, 0) != 0) _exit(126);
        if (dup2(slave_for_child, 0) < 0 || dup2(slave_for_child, 1) < 0 || dup2(slave_for_child, 2) < 0) _exit(126);
        if (slave_for_child > 2) close(slave_for_child);
        close(master);
        close(slave_retained);
        close(sigchld_pipe[0]);
        close(sigchld_pipe[1]);
        execvp(argv[1], &argv[1]);
        _exit(127); /* execvp only returns on failure */
    }

    /* Parent owns exactly: master, slave_retained, sigchld_pipe. The child's copy of
     * slave_for_child is closed here immediately; it must never linger in the parent. */
    close(slave_for_child);
    slave_for_child = -1;

    {
        char started[256];
        int n = snprintf(started, sizeof started, "{\"pid\":%d,\"slave\":\"%s\"}", (int)child, slave_path);
        queue_event(KIND_STARTED, started, (uint32_t)n);
    }

    set_nonblocking(master);
    set_nonblocking(0);
    set_nonblocking(1);

    dbuf cmd_buf;
    memset(&cmd_buf, 0, sizeof cmd_buf);
    int stdin_open = 1;
    int master_open = 1;
    int child_exited = 0;
    int exit_reported = 0;
    int teardown_started = 0;

    enum { ST_RUNNING, ST_TERMINATING, ST_KILLING, ST_DRAINING, ST_DONE } state = ST_RUNNING;
    long long deadline = -1;

    while (state != ST_DONE) {
        struct pollfd fds[4];
        int n = 0;
        int i_stdin = -1, i_master = -1, i_sigchld, i_stdout;

        if (stdin_open) { fds[n].fd = 0; fds[n].events = POLLIN; fds[n].revents = 0; i_stdin = n++; }
        if (master_open) {
            short ev = POLLIN;
            if (to_master.len > 0) ev = (short)(ev | POLLOUT);
            fds[n].fd = master; fds[n].events = ev; fds[n].revents = 0; i_master = n++;
        }
        fds[n].fd = sigchld_pipe[0]; fds[n].events = POLLIN; fds[n].revents = 0; i_sigchld = n++;
        {
            short ev = to_managed.len > 0 ? POLLOUT : 0;
            fds[n].fd = 1; fds[n].events = ev; fds[n].revents = 0; i_stdout = n++;
        }

        int timeout_ms = -1;
        if (state == ST_TERMINATING || state == ST_KILLING || state == ST_DRAINING) {
            long long rem = deadline - now_ms();
            timeout_ms = rem > 0 ? (int)rem : 0;
        }

        int pr = poll(fds, (nfds_t)n, timeout_ms);
        if (pr < 0) {
            if (errno == EINTR) continue;
            queue_error("poll failed");
            break;
        }

        if (pr == 0) {
            if (state == ST_TERMINATING) { kill(-child, SIGKILL); state = ST_KILLING; deadline = now_ms() + 2000; }
            else if (state == ST_KILLING) { queue_error("child did not exit after SIGKILL within the bounded timeout"); if (!child_exited) child_exited = 1; }
            else if (state == ST_DRAINING) { master_open = 0; }
        }

        if (i_sigchld >= 0 && (fds[i_sigchld].revents & POLLIN)) {
            unsigned char discard[64];
            while (read(sigchld_pipe[0], discard, sizeof discard) > 0) { }
            int status = 0;
            pid_t r = waitpid(child, &status, WNOHANG);
            if (r == child) {
                child_exited = 1;
                if (!exit_reported) {
                    int32_t code = WIFEXITED(status) ? WEXITSTATUS(status) : (WIFSIGNALED(status) ? -WTERMSIG(status) : -1);
                    unsigned char payload[4] = {
                        (unsigned char)(code & 0xFF), (unsigned char)((code >> 8) & 0xFF),
                        (unsigned char)((code >> 16) & 0xFF), (unsigned char)((code >> 24) & 0xFF)
                    };
                    queue_event(KIND_CHILD_EXIT, payload, 4);
                    exit_reported = 1;
                }
            }
        }

        if (i_stdin >= 0 && (fds[i_stdin].revents & (POLLIN | POLLHUP | POLLERR))) {
            unsigned char buf[8192];
            ssize_t r = read(0, buf, sizeof buf);
            if (r > 0) {
                dbuf_append(&cmd_buf, buf, (size_t)r);
                for (;;) {
                    if (cmd_buf.len < 5) break;
                    uint32_t len = (uint32_t)cmd_buf.data[1] | ((uint32_t)cmd_buf.data[2] << 8) |
                                   ((uint32_t)cmd_buf.data[3] << 16) | ((uint32_t)cmd_buf.data[4] << 24);
                    if (len > MAX_PAYLOAD) {
                        queue_error("command payload exceeds the 16 MiB envelope limit");
                        stdin_open = 0;
                        if (state == ST_RUNNING) { kill(-child, SIGTERM); state = ST_TERMINATING; deadline = now_ms() + 5000; }
                        cmd_buf.len = 0;
                        break;
                    }
                    if (cmd_buf.len < 5 + (size_t)len) break;
                    unsigned char kind = cmd_buf.data[0];
                    unsigned char *payload = cmd_buf.data + 5;
                    if (kind == KIND_INPUT) {
                        dbuf_append(&to_master, payload, len);
                    } else if (kind == KIND_RESIZE && len >= 4) {
                        uint16_t rows = (uint16_t)(payload[0] | (payload[1] << 8));
                        uint16_t cols = (uint16_t)(payload[2] | (payload[3] << 8));
                        struct winsize ws;
                        memset(&ws, 0, sizeof ws);
                        ws.ws_row = rows;
                        ws.ws_col = cols;
                        ioctl(master, TIOCSWINSZ, &ws);
                    } else if (kind == KIND_TERMINATE) {
                        if (state == ST_RUNNING) { kill(-child, SIGTERM); state = ST_TERMINATING; deadline = now_ms() + 5000; }
                    }
                    dbuf_consume(&cmd_buf, 5 + (size_t)len);
                }
            } else if (r == 0 || (r < 0 && errno != EAGAIN && errno != EWOULDBLOCK && errno != EINTR)) {
                stdin_open = 0;
                if (state == ST_RUNNING) { kill(-child, SIGTERM); state = ST_TERMINATING; deadline = now_ms() + 5000; }
            }
        }

        if (i_master >= 0 && (fds[i_master].revents & POLLOUT) && to_master.len > 0) {
            ssize_t w = write(master, to_master.data, to_master.len);
            if (w > 0) dbuf_consume(&to_master, (size_t)w);
            else if (w < 0 && errno != EAGAIN && errno != EWOULDBLOCK && errno != EINTR) to_master.len = 0;
        }

        if (i_master >= 0 && (fds[i_master].revents & (POLLIN | POLLHUP | POLLERR))) {
            unsigned char buf[65536];
            ssize_t r = read(master, buf, sizeof buf);
            if (r > 0) queue_event(KIND_OUTPUT, buf, (uint32_t)r);
            else if (r == 0) master_open = 0;
            else if (r < 0 && errno == EIO) master_open = 0;
            else if (r < 0 && errno != EAGAIN && errno != EWOULDBLOCK && errno != EINTR) master_open = 0;
        }

        if (i_stdout >= 0 && (fds[i_stdout].revents & POLLOUT) && to_managed.len > 0) {
            ssize_t w = write(1, to_managed.data, to_managed.len);
            if (w > 0) dbuf_consume(&to_managed, (size_t)w);
            else if (w < 0 && errno != EAGAIN && errno != EWOULDBLOCK && errno != EINTR) break;
        }
        if (i_stdout >= 0 && (fds[i_stdout].revents & (POLLERR | POLLHUP))) {
            stdin_open = 0;
            if (state == ST_RUNNING) { kill(-child, SIGTERM); state = ST_TERMINATING; deadline = now_ms() + 5000; }
        }

        if (child_exited && !teardown_started) {
            teardown_started = 1;
            send_mode_snapshot(slave_retained, "after");
            close(slave_retained);
            slave_retained = -1;
            state = ST_DRAINING;
            deadline = now_ms() + 2000;
            stdin_open = 0;
        }

        if (teardown_started && !master_open && to_managed.len == 0) state = ST_DONE;
    }

    if (master >= 0) close(master);
    while (to_managed.len > 0) {
        ssize_t w = write(1, to_managed.data, to_managed.len);
        if (w > 0) dbuf_consume(&to_managed, (size_t)w);
        else if (w < 0 && errno != EAGAIN && errno != EWOULDBLOCK && errno != EINTR) break;
    }
    return 0;
}
