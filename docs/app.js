/* Bazaq Download Site & Search Guide — Client Logic (v5) */
(function () {
  'use strict';

  const REPO = 'Tzadikvtovlo/Bazaq';
  const THEME_KEY = 'bazaq-theme';

  /* ---------- Fallback Release Metadata (updated automatically via GitHub API) ---------- */
  const FALLBACK_RELEASE = {
    tag_name: 'v1.4.7',
    published_at: '2026-12-20T00:00:00Z',
    html_url: `https://github.com/${REPO}/releases/tag/v1.4.7`,
    body: '',
    assets: [
      {
        name: 'Bazaq-v1.4.7-Setup.exe',
        size: 2262470,
        browser_download_url: `https://github.com/${REPO}/releases/download/v1.4.7/Bazaq-v1.4.7-Setup.exe`,
      },
      {
        name: 'Bazaq-v1.4.7-Full-Setup.exe',
        size: 62288292,
        browser_download_url: `https://github.com/${REPO}/releases/download/v1.4.7/Bazaq-v1.4.7-Full-Setup.exe`,
      },
      {
        name: 'Bazaq-v1.4.7-Portable.exe',
        size: 512149,
        browser_download_url: `https://github.com/${REPO}/releases/download/v1.4.7/Bazaq-v1.4.7-Portable.exe`,
      },
      {
        name: 'windowsdesktop-runtime-10.0-win-x64.exe',
        size: 60025416,
        browser_download_url: `https://github.com/${REPO}/releases/download/v1.4.7/windowsdesktop-runtime-10.0-win-x64.exe`,
      },
    ],
  };

  /* ---------- Theme Toggle (Light default, persisted in localStorage) ---------- */
  function getTheme() {
    const saved = localStorage.getItem(THEME_KEY);
    return saved === 'dark' || saved === 'light' ? saved : 'light';
  }
  function applyTheme(theme, syncHero) {
    document.documentElement.setAttribute('data-theme', theme);
    localStorage.setItem(THEME_KEY, theme);
    const toggle = document.getElementById('theme-toggle');
    if (toggle) {
      toggle.setAttribute('aria-label', theme === 'dark' ? 'מעבר למצב בהיר' : 'מעבר למצב כהה');
      toggle.setAttribute('title', theme === 'dark' ? 'מצב בהיר' : 'מצב כהה');
    }
    const theaterBtn = document.getElementById('theater-theme-toggle');
    if (theaterBtn) {
      theaterBtn.textContent = theme === 'dark' ? 'עברו למצב בהיר באתר' : 'עברו למצב כהה באתר';
    }
    if (syncHero && typeof setHeroView === 'function') {
      setHeroView(theme === 'dark' ? 'tiles-dark' : 'list-light');
    }
  }
  function toggleTheme() {
    const cur = document.documentElement.getAttribute('data-theme') || 'light';
    applyTheme(cur === 'dark' ? 'light' : 'dark', true);
  }
  applyTheme(getTheme(), false);
  document.getElementById('theme-toggle')?.addEventListener('click', toggleTheme);
  document.getElementById('theater-theme-toggle')?.addEventListener('click', toggleTheme);

  /* ---------- Formatting Helpers ---------- */
  function formatBytes(bytes) {
    if (!Number.isFinite(bytes) || bytes <= 0) return '';
    if (bytes >= 1024 * 1024) return (bytes / (1024 * 1024)).toFixed(1) + ' MB';
    return Math.round(bytes / 1024) + ' KB';
  }
  function formatDate(iso) {
    try {
      const d = new Date(iso);
      const dd = String(d.getDate()).padStart(2, '0');
      const mm = String(d.getMonth() + 1).padStart(2, '0');
      return `${dd}.${mm}.${d.getFullYear()}`;
    } catch {
      return '';
    }
  }
  function escapeHtml(s) {
    return String(s).replace(/[&<>"']/g, (c) => ({
      '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;',
    }[c]));
  }

  /* ---------- Release Resolution (Strict Lite Choice default!) ---------- */
  function pickAssets(assets) {
    const list = Array.isArray(assets) ? assets : [];
    const lite =
      list.find((a) => /^Bazaq-v[\d.]+-Setup\.exe$/i.test(a.name) && !/-Full-Setup\.exe$/i.test(a.name)) ||
      list.find((a) => /Setup-Lite\.exe$/i.test(a.name)) ||
      list.find((a) => /-Setup\.exe$/i.test(a.name) && !/-Full-Setup\.exe$/i.test(a.name));
    const full = list.find((a) => /-Full-Setup\.exe$/i.test(a.name));
    const portable = list.find((a) => /-Portable\.exe$/i.test(a.name));
    const runtime = list.find((a) => /windowsdesktop-runtime/i.test(a.name));
    return { lite, full, portable, runtime };
  }

  function applyRelease(rel) {
    if (!rel) return;
    const { lite, full, portable, runtime } = pickAssets(rel.assets);
    const setText = (id, val) => { const el = document.getElementById(id); if (el && val) el.textContent = val; };
    const setHref = (id, url) => { const el = document.getElementById(id); if (el && url) el.href = url; };

    setText('hero-ver', rel.tag_name || 'v1.4.7');
    setText('dl-ver', rel.tag_name || 'v1.4.7');
    if (rel.published_at) setText('hero-date', formatDate(rel.published_at));

    if (lite) {
      const sz = formatBytes(lite.size);
      setText('hero-size', sz);
      setText('hero-btn-size', sz);
      setText('spec-size', sz);
      setText('dl-default-size', sz);
      setText('dl-default-file', lite.name);
      setHref('hero-dl-btn', lite.browser_download_url);
      setHref('nav-dl-btn', lite.browser_download_url);
      setHref('dl-default-btn', lite.browser_download_url);
    }
    if (full) {
      setText('dl-full-file', full.name);
      setText('dl-full-size', formatBytes(full.size));
      setHref('dl-full-btn', full.browser_download_url);
    }
    if (portable) {
      setText('dl-portable-file', portable.name);
      setText('dl-portable-size', formatBytes(portable.size));
      setHref('dl-portable-btn', portable.browser_download_url);
    }
    if (runtime) {
      setText('dl-runtime-file', runtime.name);
      setText('dl-runtime-size', formatBytes(runtime.size));
      setHref('dl-runtime-btn', runtime.browser_download_url);
    }

    const notesEl = document.getElementById('release-notes-body');
    if (notesEl) {
      if (rel.body && rel.body.trim()) {
        notesEl.textContent = rel.body.replace(/^#+\s*/gm, '').trim();
      } else {
        notesEl.textContent = `גרסה ${rel.tag_name || ''} זמינה להורדה ב-GitHub Releases.`;
      }
    }
  }

  applyRelease(FALLBACK_RELEASE);
  if (document.getElementById('dl-default-btn')) {
    fetch(`https://api.github.com/repos/${REPO}/releases/latest`, {
      headers: { Accept: 'application/vnd.github+json' },
    })
      .then((r) => (r.ok ? r.json() : null))
      .then((data) => { if (data && data.tag_name) applyRelease(data); })
      .catch(() => { /* Keep verified fallback */ });
  }

  /* ---------- Hero App View Switcher ---------- */
  const stageBtns = document.querySelectorAll('.seg-btn[data-view]');
  const stageImgs = document.querySelectorAll('.win-stage img[data-view]');
  const stageCap = document.getElementById('stage-caption');
  const CAPTIONS = {
    'list-light': 'תצוגת רשימה בהירה — מיון לפי שם, תיקייה, גודל, תאריך או סוג',
    'tiles-light': 'תצוגת קוביות בהירה — סמלים גדולים וברורים לסינון מהיר',
    'tiles-dark': 'תצוגת קוביות כהה — מותאמת למצב כהה של Windows',
  };
  function setHeroView(view) {
    stageBtns.forEach((b) => {
      const active = b.getAttribute('data-view') === view;
      b.classList.toggle('active', active);
      b.setAttribute('aria-pressed', active ? 'true' : 'false');
    });
    stageImgs.forEach((img) => {
      img.classList.toggle('active', img.getAttribute('data-view') === view);
    });
    if (stageCap && CAPTIONS[view]) stageCap.textContent = CAPTIONS[view];
  }
  if (getTheme() === 'dark' && stageBtns.length) {
    setHeroView('tiles-dark');
  }
  stageBtns.forEach((btn) => {
    btn.addEventListener('click', () => {
      setHeroView(btn.getAttribute('data-view'));
    });
  });

  /* ---------- Interactive Light / Dark Comparison Slider ---------- */
  const compare = document.getElementById('compare-slider');
  if (compare) {
    const overlay = compare.querySelector('.compare-overlay');
    const handle = compare.querySelector('.compare-handle');
    let pct = 50;
    let dragging = false;

    const setPos = (val) => {
      pct = Math.max(4, Math.min(96, val));
      overlay.style.clipPath = `inset(0 0 0 ${pct}%)`;
      handle.style.left = pct + '%';
      compare.setAttribute('aria-valuenow', String(Math.round(pct)));
    };
    const updateFromClientX = (clientX) => {
      const rect = compare.getBoundingClientRect();
      if (rect.width <= 0) return;
      setPos(((clientX - rect.left) / rect.width) * 100);
    };

    setPos(50);
    compare.addEventListener('pointerdown', (e) => {
      dragging = true;
      compare.setPointerCapture(e.pointerId);
      updateFromClientX(e.clientX);
    });
    compare.addEventListener('pointermove', (e) => {
      if (!dragging) return;
      updateFromClientX(e.clientX);
    });
    compare.addEventListener('pointerup', () => { dragging = false; });
    compare.addEventListener('pointercancel', () => { dragging = false; });
    compare.addEventListener('keydown', (e) => {
      if (e.key === 'ArrowLeft') { e.preventDefault(); setPos(pct - 5); }
      if (e.key === 'ArrowRight') { e.preventDefault(); setPos(pct + 5); }
    });
  }

  /* ---------- Interactive Live Search Workbench ---------- */
  const DEMO_FILES = [
    { name: 'דוח_שנתי_2026.pdf', dir: 'C:\\BazaqDemo\\מסמכים', ext: 'PDF', cls: 'ext-pdf', size: '1.4 MB', date: '18/12/2026' },
    { name: 'דוח_שנתי_2025.pdf', dir: 'C:\\BazaqDemo\\מסמכים', ext: 'PDF', cls: 'ext-pdf', size: '1.1 MB', date: '04/01/2026' },
    { name: 'חשבונית_104.pdf', dir: 'C:\\BazaqDemo\\כספים', ext: 'PDF', cls: 'ext-pdf', size: '240 KB', date: '11/12/2026' },
    { name: 'חשבונית_2026_ספק.pdf', dir: 'C:\\BazaqDemo\\כספים', ext: 'PDF', cls: 'ext-pdf', size: '310 KB', date: '16/12/2026' },
    { name: 'סיכום_פגישה.docx', dir: 'C:\\BazaqDemo\\מסמכים', ext: 'DOCX', cls: 'ext-doc', size: '84 KB', date: '19/12/2026' },
    { name: 'תקציב_משפחתי.xlsx', dir: 'C:\\BazaqDemo\\כספים', ext: 'XLSX', cls: 'ext-xls', size: '162 KB', date: '14/12/2026' },
    { name: 'טיול_בגליל_01.jpg', dir: 'C:\\BazaqDemo\\תמונות', ext: 'JPG', cls: 'ext-img', size: '3.6 MB', date: '22/08/2026' },
    { name: 'IMG_2026_01.JPG', dir: 'C:\\BazaqDemo\\תמונות', ext: 'JPG', cls: 'ext-img', size: '4.1 MB', date: '02/09/2026' },
    { name: 'שקיעה_בים.jpg', dir: 'C:\\BazaqDemo\\תמונות', ext: 'JPG', cls: 'ext-img', size: '4.0 MB', date: '19/07/2026' },
    { name: 'רקע_כחול.png', dir: 'C:\\BazaqDemo\\תמונות', ext: 'PNG', cls: 'ext-img', size: '980 KB', date: '04/11/2026' },
    { name: 'logo.svg', dir: 'C:\\BazaqDemo\\עיצוב', ext: 'SVG', cls: 'ext-img', size: '14 KB', date: '08/10/2026' },
    { name: 'סרטון_קצר.mp4', dir: 'C:\\BazaqDemo\\וידאו', ext: 'MP4', cls: 'ext-med', size: '24.2 MB', date: '26/11/2026' },
    { name: 'קטע_נגינה.mp3', dir: 'C:\\BazaqDemo\\מוזיקה', ext: 'MP3', cls: 'ext-med', size: '5.4 MB', date: '30/06/2026' },
    { name: 'archive_2025.zip', dir: 'C:\\BazaqDemo\\גיבויים', ext: 'ZIP', cls: 'ext-arc', size: '18.0 MB', date: '01/12/2026' },
    { name: 'backup_2026.rar', dir: 'C:\\BazaqDemo\\גיבויים', ext: 'RAR', cls: 'ext-arc', size: '22.4 MB', date: '15/12/2026' },
    { name: 'config.json', dir: 'C:\\BazaqDemo\\פרויקטים', ext: 'JSON', cls: '', size: '4 KB', date: '16/12/2026' },
  ];

  const wbInput = document.getElementById('wb-input');
  const wbCase = document.getElementById('wb-case');
  const wbRegex = document.getElementById('wb-regex');
  const wbBody = document.getElementById('wb-tbody');
  const wbCount = document.getElementById('wb-count');
  const wbError = document.getElementById('wb-error');

  if (wbInput && wbBody) {
    let matchCase = false;
    let useRegex = false;

    function wildcardToRegex(pat) {
      const escaped = pat.replace(/[.+^${}()|[\]\\]/g, '\\$&');
      return escaped.replace(/\*/g, '.*').replace(/\?/g, '.');
    }

    function highlightName(name, regexes) {
      if (!regexes.length) return escapeHtml(name);
      const flags = matchCase ? 'g' : 'gi';
      const ranges = [];
      regexes.forEach((src) => {
        try {
          const r = new RegExp(src.source, flags);
          let m;
          while ((m = r.exec(name)) !== null) {
            if (!m[0].length) { r.lastIndex++; continue; }
            ranges.push([m.index, m.index + m[0].length]);
          }
        } catch { /* ignore */ }
      });
      if (!ranges.length) return escapeHtml(name);
      ranges.sort((a, b) => a[0] - b[0]);
      const merged = [ranges[0]];
      for (let i = 1; i < ranges.length; i++) {
        const last = merged[merged.length - 1];
        if (ranges[i][0] <= last[1]) last[1] = Math.max(last[1], ranges[i][1]);
        else merged.push(ranges[i]);
      }
      let out = '';
      let pos = 0;
      for (const [s, e] of merged) {
        out += escapeHtml(name.slice(pos, s)) + '<mark class="hl">' + escapeHtml(name.slice(s, e)) + '</mark>';
        pos = e;
      }
      return out + escapeHtml(name.slice(pos));
    }

    function renderFileName(name, regexes) {
      const dot = name.lastIndexOf('.');
      const hasHebrew = /[\u0590-\u05FF]/.test(name);
      if (dot > 0 && hasHebrew) {
        const fullHl = highlightName(name, regexes);
        // If highlight doesn't span across the dot, split base & ext cleanly so .pdf stays on the right
        const base = name.slice(0, dot);
        const ext = name.slice(dot);
        if (!fullHl.includes('<mark')) {
          return `<span class="fname-wrap"><span dir="rtl">${escapeHtml(base)}</span><span class="fname-ext">${escapeHtml(ext)}</span></span>`;
        }
        return `<span class="fname-wrap"><span dir="rtl">${highlightName(base, regexes)}</span><span class="fname-ext">${highlightName(ext, regexes)}</span></span>`;
      }
      return `<bdi dir="ltr">${highlightName(name, regexes)}</bdi>`;
    }

    function render() {
      const raw = wbInput.value.trim();
      if (wbError) { wbError.classList.remove('show'); wbError.textContent = ''; }

      let matched = DEMO_FILES;
      let regexes = [];

      if (raw) {
        const flags = matchCase ? '' : 'i';
        if (useRegex) {
          try {
            const rx = new RegExp(raw, flags);
            regexes = [rx];
            matched = DEMO_FILES.filter((f) => rx.test(f.name));
          } catch (err) {
            if (wbError) {
              wbError.textContent = 'ביטוי רגולרי לא תקין: ' + err.message;
              wbError.classList.add('show');
            }
            matched = [];
          }
        } else {
          // Support spaces as AND terms + * and ? wildcards + | OR inside a term
          const terms = raw.split(/\s+/).filter(Boolean);
          try {
            regexes = terms.map((t) => {
              if (t.includes('|')) {
                const parts = t.split('|').filter(Boolean).map(wildcardToRegex);
                return new RegExp('(?:' + parts.join('|') + ')', flags);
              }
              return new RegExp(wildcardToRegex(t), flags);
            });
            matched = DEMO_FILES.filter((f) => regexes.every((rx) => rx.test(f.name)));
          } catch {
            matched = [];
          }
        }
      }

      if (wbCount) {
        wbCount.textContent = `נמצאו ${matched.length} מתוך ${DEMO_FILES.length} קבצים`;
      }

      if (!matched.length) {
        wbBody.innerHTML = '<tr><td colspan="4" class="wb-empty">לא נמצאו קבצים התואמים לחיפוש. נסו מילה קצרה יותר או כבו את סינון הרישיות.</td></tr>';
        return;
      }

      wbBody.innerHTML = matched.map((f) => `
        <tr>
          <td>
            <span class="file-name-cell">
              <span class="ext-tag ${f.cls}">${escapeHtml(f.ext)}</span>
              ${renderFileName(f.name, regexes)}
            </span>
          </td>
          <td><bdi dir="ltr" class="mono" style="font-size:0.82rem;color:var(--ink-3);">${escapeHtml(f.dir)}</bdi></td>
          <td class="col-left mono" style="font-size:0.84rem;"><bdi dir="ltr">${escapeHtml(f.size)}</bdi></td>
          <td class="col-left mono" style="font-size:0.82rem;color:var(--ink-3);"><bdi dir="ltr">${escapeHtml(f.date)}</bdi></td>
        </tr>
      `).join('');
    }

    const setMode = (nextCase, nextRegex) => {
      matchCase = nextCase;
      useRegex = nextRegex;
      wbCase?.classList.toggle('active', matchCase);
      wbCase?.setAttribute('aria-pressed', matchCase ? 'true' : 'false');
      wbRegex?.classList.toggle('active', useRegex);
      wbRegex?.setAttribute('aria-pressed', useRegex ? 'true' : 'false');
    };

    wbInput.addEventListener('input', render);
    wbCase?.addEventListener('click', () => { setMode(!matchCase, useRegex); render(); });
    wbRegex?.addEventListener('click', () => { setMode(matchCase, !useRegex); render(); });

    document.querySelectorAll('[data-preset]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const q = btn.getAttribute('data-preset') || '';
        const rx = btn.getAttribute('data-regex') === '1';
        const cs = btn.getAttribute('data-case') === '1';
        wbInput.value = q;
        setMode(cs, rx);
        render();
        if (btn.classList.contains('try-btn')) {
          wbInput.scrollIntoView({ behavior: 'smooth', block: 'center' });
          wbInput.focus({ preventScroll: true });
        }
      });
    });

    render();
  }
})();
