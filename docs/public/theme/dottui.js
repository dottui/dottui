// Keyboard repairs for mdBook 0.5.4's own markup.
(() => {
    // The sidebar toggle is a label for a hidden checkbox, which a keyboard cannot press.
    const toggle = document.getElementById('mdbook-sidebar-toggle');
    toggle?.addEventListener('keydown', e => {
        if (e.key === 'Enter' || e.key === ' ') {
            e.preventDefault();
            toggle.click();
        }
    });

    // mdBook scrolls the sidebar to the current chapter, and Chromium then starts Tab from there. Start it from the
    // top of the page, at the skip link, unless the address names a place in the page.
    if (!location.hash && document.activeElement === document.body) {
        const start = document.createElement('span');
        start.tabIndex = -1;
        document.body.prepend(start);
        start.focus({ preventScroll: true });
        start.remove();
    }

    // A block that scrolls sideways takes focus, so the arrow keys can scroll it.
    const blocks = document.querySelectorAll('pre > code, .table-wrapper');
    const update = () => {
        for (const block of blocks) {
            if (block.scrollWidth > block.clientWidth) block.tabIndex = 0;
            else block.removeAttribute('tabindex');
        }
    };
    update();
    addEventListener('resize', update);
    addEventListener('load', update);
})();
