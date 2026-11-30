// Puts right what the modern template builds at run time: scrolling blocks nobody can reach by keyboard, a theme
// menu link with no role, and headings that skip levels.
function roles() {
  for (const menu of document.querySelectorAll('a[title="Change theme"]:not([role])')) menu.setAttribute('role', 'button')
}

function repair(root = document) {
  for (const heading of root.querySelectorAll('#affix h5, #affix h6')) {
    heading.setAttribute('role', 'heading')
    heading.setAttribute('aria-level', heading.tagName === 'H5' ? '2' : '3')
  }
  for (const block of root.querySelectorAll('pre, pre code, .table-responsive')) {
    if (block.scrollWidth > block.clientWidth) block.tabIndex = 0
    else block.removeAttribute('tabindex')
  }
}

let queued = false
function queue() {
  // Before the next paint, so nothing meets the theme menu link while it has no role.
  roles()
  if (queued) return
  queued = true
  requestAnimationFrame(() => {
    queued = false
    repair()
  })
}

export default {
  iconLinks: [
    { icon: 'book', href: new URL('../../index.html', import.meta.url).href, title: 'Guide' },
    { icon: 'github', href: 'https://github.com/dottui/dottui', title: 'dotTUI on GitHub' },
  ],
  start() {
    new MutationObserver(queue).observe(document.body, { childList: true, subtree: true })
    addEventListener('resize', queue)
    queue()
  },
}
