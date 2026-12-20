/*
 * vMac-M website
 * Copyright (C) 2026 SvenGDK
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * Every page works without this file. It adds: the light and dark switch, the menu on small screens,
 * copy buttons, pictures shown large, the place in a long page, the newest release (release.json),
 * and motion where the visitor's system allows it.
 */

const root = document.documentElement;
const motion = window.matchMedia('(prefers-reduced-motion: no-preference)');
const THEME_KEY = 'vmacm-theme';

/* ----------------------------------------------------------------------------- light and dark */

function systemTheme() {
  return window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
}

function currentTheme() {
  return root.dataset.theme || systemTheme();
}

function labelThemeButtons() {
  const next = currentTheme() === 'dark' ? 'light' : 'dark';
  for (const button of document.querySelectorAll('[data-theme-toggle]')) {
    button.setAttribute('aria-label', `Switch to the ${next} theme`);
    button.setAttribute('title', `Switch to the ${next} theme`);
  }
}

for (const button of document.querySelectorAll('[data-theme-toggle]')) {
  button.addEventListener('click', () => {
    const next = currentTheme() === 'dark' ? 'light' : 'dark';
    if (next === systemTheme()) {
      delete root.dataset.theme;
      try { localStorage.removeItem(THEME_KEY); } catch { /* storage may be off */ }
    } else {
      root.dataset.theme = next;
      try { localStorage.setItem(THEME_KEY, next); } catch { /* storage may be off */ }
    }
    labelThemeButtons();
  });
}
window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', labelThemeButtons);
labelThemeButtons();

/* ----------------------------------------------------------------------------- menu on small screens */

const header = document.querySelector('.site-header');
const menuButton = document.querySelector('.menu-toggle');
const menu = document.getElementById('site-menu');

function setMenu(open) {
  if (!header || !menuButton || !menu) return;
  header.classList.toggle('is-open', open);
  menuButton.setAttribute('aria-expanded', String(open));
  menuButton.setAttribute('aria-label', open ? 'Close the menu' : 'Open the menu');
  menu.hidden = !open;
}

if (menuButton && menu) {
  menuButton.addEventListener('click', () => setMenu(menuButton.getAttribute('aria-expanded') !== 'true'));
  menu.addEventListener('click', (event) => {
    if (event.target.closest('a')) setMenu(false);
  });
  document.addEventListener('keydown', (event) => {
    if (event.key === 'Escape' && header.classList.contains('is-open')) {
      setMenu(false);
      menuButton.focus();
    }
  });
  window.matchMedia('(min-width: 64rem)').addEventListener('change', (event) => {
    if (event.matches) setMenu(false);
  });
}

/* ----------------------------------------------------------------------------- copy buttons */

async function copyText(text) {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    const area = document.createElement('textarea');
    area.value = text;
    area.setAttribute('readonly', '');
    area.style.position = 'fixed';
    area.style.opacity = '0';
    document.body.append(area);
    area.select();
    let done = false;
    try { done = document.execCommand('copy'); } catch { done = false; }
    area.remove();
    return done;
  }
}

for (const button of document.querySelectorAll('.copy')) {
  const label = button.querySelector('.copy-label');
  const idle = label ? label.textContent : '';
  button.addEventListener('click', async () => {
    let text = button.dataset.copy;
    if (!text) {
      const code = button.closest('.code')?.querySelector('pre code');
      text = code ? code.textContent : '';
    }
    if (!text) return;
    const done = await copyText(text.replace(/\n$/, ''));
    button.classList.toggle('is-done', done);
    if (label) label.textContent = done ? 'Copied' : 'Press Ctrl+C';
    clearTimeout(button.timer);
    button.timer = setTimeout(() => {
      button.classList.remove('is-done');
      if (label) label.textContent = idle;
    }, 2200);
  });
}

/* ----------------------------------------------------------------------------- pictures shown large */

let lightbox;

function openPicture(link) {
  if (!lightbox) {
    lightbox = document.createElement('dialog');
    lightbox.className = 'lightbox';
    lightbox.setAttribute('aria-label', 'Picture');
    lightbox.innerHTML =
      '<button class="lightbox-close" type="button" aria-label="Close the picture">' +
      '<svg class="icon" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round"><path d="M6 6l12 12M18 6 6 18"/></svg>' +
      '</button><img alt=""><p></p>';
    document.body.append(lightbox);
    lightbox.querySelector('.lightbox-close').addEventListener('click', () => lightbox.close());
    lightbox.addEventListener('click', (event) => {
      if (event.target === lightbox) lightbox.close();
    });
  }
  const img = link.querySelector('img');
  const big = lightbox.querySelector('img');
  big.src = link.href;
  big.alt = img ? img.alt : '';
  const caption = link.closest('figure')?.querySelector('figcaption');
  lightbox.querySelector('p').textContent = caption ? caption.textContent.trim() : '';
  lightbox.querySelector('p').hidden = !caption;
  if (typeof lightbox.showModal === 'function') lightbox.showModal();
  else window.location.href = link.href;
}

for (const link of document.querySelectorAll('a[data-zoom]')) {
  link.addEventListener('click', (event) => {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    openPicture(link);
  });
}

/* ----------------------------------------------------------------------------- contents of long pages */

const toc = document.querySelector('.toc');
if (toc) {
  const details = toc.querySelector('details');
  const wide = window.matchMedia('(min-width: 68rem)');
  const fit = () => { if (details) details.open = wide.matches; };
  fit();
  wide.addEventListener('change', fit);
  toc.addEventListener('click', (event) => {
    if (event.target.closest('a') && !wide.matches && details) details.open = false;
  });

  const links = new Map();
  for (const a of toc.querySelectorAll('a[href^="#"]')) links.set(decodeURIComponent(a.hash.slice(1)), a);
  const heads = [...links.keys()].map((id) => document.getElementById(id)).filter(Boolean);
  if ('IntersectionObserver' in window && heads.length) {
    const visible = new Set();
    const mark = () => {
      let current = null;
      for (const head of heads) {
        if (head.getBoundingClientRect().top < window.innerHeight * 0.35) current = head;
      }
      if (!current) current = heads[0];
      for (const [id, a] of links) {
        if (id === current.id) a.setAttribute('aria-current', 'true');
        else a.removeAttribute('aria-current');
      }
    };
    const observer = new IntersectionObserver((entries) => {
      for (const entry of entries) {
        if (entry.isIntersecting) visible.add(entry.target);
        else visible.delete(entry.target);
      }
      mark();
    }, { rootMargin: '-20% 0px -60% 0px' });
    heads.forEach((head) => observer.observe(head));
    let ticking = false;
    window.addEventListener('scroll', () => {
      if (ticking) return;
      ticking = true;
      requestAnimationFrame(() => { mark(); ticking = false; });
    }, { passive: true });
    mark();
  }
}

/* ----------------------------------------------------------------------------- back to the top */

const toTop = document.querySelector('.to-top');
if (toTop) {
  const show = () => toTop.classList.toggle('is-shown', window.scrollY > window.innerHeight * 1.5);
  window.addEventListener('scroll', show, { passive: true });
  show();
}

/* ----------------------------------------------------------------------------- motion as things come into view */

const reveals = document.querySelectorAll('.reveal, .chart');
if (!motion.matches || !('IntersectionObserver' in window)) {
  reveals.forEach((element) => element.classList.add('is-in'));
} else if (reveals.length) {
  const waiting = new Set(reveals);
  const show = (element) => {
    element.classList.add('is-in');
    waiting.delete(element);
    observer.unobserve(element);
  };
  const observer = new IntersectionObserver((entries) => {
    for (const entry of entries) if (entry.isIntersecting) show(entry.target);
  }, { rootMargin: '0px 0px -8% 0px', threshold: 0.08 });
  reveals.forEach((element) => observer.observe(element));
  // A jump past content (a link to a section, the End key) gives the observer no frame in which it sees it:
  // once the page rests, everything above the window's bottom shows.
  let timer;
  const sweep = () => {
    for (const element of waiting) if (element.getBoundingClientRect().top < window.innerHeight) show(element);
    if (!waiting.size) window.removeEventListener('scroll', onScroll);
  };
  const onScroll = () => { clearTimeout(timer); timer = setTimeout(sweep, 150); };
  window.addEventListener('scroll', onScroll, { passive: true });
  window.addEventListener('load', sweep);
}

/* ----------------------------------------------------------------------------- the newest release */

// release.json lies beside the pages: the website's workflow writes the newest release into it as it
// publishes the site, so no visitor's browser asks another server.
async function latestRelease() {
  const response = await fetch('release.json', { cache: 'no-cache' });
  if (!response.ok) throw new Error(`release.json: ${response.status}`);
  const json = await response.json();
  return {
    version: String(json.version || ''),
    date: json.date || '',
    page: json.page || '',
    size: Number(json.size) || 0,
    digest: typeof json.digest === 'string' ? json.digest.replace(/^sha256:/i, '') : '',
    url: json.url || '',
  };
}

const releaseFields = document.querySelectorAll('[data-release]');
if (releaseFields.length && 'fetch' in window) {
  latestRelease().then((release) => {
    if (!release.version) return;
    const megabytes = release.size ? `${Math.round(release.size / 1048576)} MB` : '';
    // the day as GitHub counts it, the same for every visitor
    const date = release.date ? new Intl.DateTimeFormat('en', { dateStyle: 'long', timeZone: 'UTC' }).format(new Date(release.date)) : '';
    for (const element of releaseFields) {
      const field = element.dataset.release;
      if (field === 'version') element.textContent = release.version;
      else if (field === 'size' && megabytes) element.textContent = megabytes;
      else if (field === 'date' && date) {
        element.textContent = date;
        if (element.tagName === 'TIME') element.dateTime = release.date.slice(0, 10);
      } else if (field === 'digest' && release.digest) element.textContent = release.digest;
      else if (field === 'digest-copy' && release.digest) element.dataset.copy = release.digest;
      else if (field === 'page' && release.page) element.href = release.page;
    }
  }).catch(() => { /* the page keeps the release it was written with */ });
}

/* ----------------------------------------------------------------------------- visitors on other systems */

const platformNote = document.querySelector('[data-platform-note]');
if (platformNote) {
  const ua = navigator.userAgent;
  const platform = (navigator.userAgentData && navigator.userAgentData.platform) || '';
  let name = '';
  if (/iPhone|iPad|iPod/.test(ua) || (/Macintosh/.test(ua) && navigator.maxTouchPoints > 1)) name = 'iOS or iPadOS';
  else if (/Android/i.test(ua) || platform === 'Android') name = 'Android';
  else if (/Mac OS X|Macintosh/.test(ua) || platform === 'macOS') name = 'macOS';
  else if (/CrOS/.test(ua) || platform === 'Chrome OS') name = 'ChromeOS';
  else if (/Linux/.test(ua) || platform === 'Linux') name = 'Linux';
  if (name) {
    const slot = platformNote.querySelector('[data-platform-name]');
    if (slot) slot.textContent = name;
    platformNote.hidden = false;
  } else if (navigator.userAgentData && navigator.userAgentData.getHighEntropyValues) {
    navigator.userAgentData.getHighEntropyValues(['architecture']).then((values) => {
      if (values.architecture === 'arm') {
        const slot = platformNote.querySelector('[data-platform-name]');
        if (slot) slot.textContent = 'Windows on an Arm processor';
        platformNote.hidden = false;
      }
    }).catch(() => {});
  }
}
