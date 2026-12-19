(function () {
  const REPO = "Tzadikvtovlo/Bazaq";
  const FALLBACK_RELEASE = {
    tag_name: "v1.4.6",
    published_at: "2026-12-19T21:49:00Z",
    html_url: "https://github.com/Tzadikvtovlo/Bazaq/releases/tag/v1.4.6",
    body: "גרסה v1.4.6 — סגירה מיידית (הסתרת חלון והסרת אייקון מהמגש מיד, שמירת מטמון במקביל רק לכוננים שהשתנו וסגירת מאזינים במקביל), אייקונים חדים בתצוגת קוביות, וכפתורי אייקון נקיים למצב בהיר/כהה/מערכת ולמצב קומפקטי.",
    assets: [
      {
        name: "Bazaq-v1.4.6-Full-Setup.exe",
        size: 62288284,
        browser_download_url: "https://github.com/Tzadikvtovlo/Bazaq/releases/download/v1.4.6/Bazaq-v1.4.6-Full-Setup.exe"
      },
      {
        name: "Bazaq-v1.4.6-Portable.exe",
        size: 512149,
        browser_download_url: "https://github.com/Tzadikvtovlo/Bazaq/releases/download/v1.4.6/Bazaq-v1.4.6-Portable.exe"
      },
      {
        name: "Bazaq-v1.4.6-Setup-Lite.exe",
        size: 2261823,
        browser_download_url: "https://github.com/Tzadikvtovlo/Bazaq/releases/download/v1.4.6/Bazaq-v1.4.6-Setup-Lite.exe"
      },
      {
        name: "windowsdesktop-runtime-10.0-win-x64.exe",
        size: 60025416,
        browser_download_url: "https://github.com/Tzadikvtovlo/Bazaq/releases/download/v1.4.6/windowsdesktop-runtime-10.0-win-x64.exe"
      }
    ]
  };

  // Theme handling
  const THEME_KEY = "bazaq_site_theme";
  function getPreferredTheme() {
    const saved = localStorage.getItem(THEME_KEY);
    if (saved === "light" || saved === "dark") return saved;
    return window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
  }

  function applyTheme(theme) {
    document.documentElement.classList.toggle("dark", theme === "dark");
    document.querySelectorAll("[data-theme-toggle]").forEach((btn) => {
      const sun = btn.querySelector(".icon-sun");
      const moon = btn.querySelector(".icon-moon");
      if (sun && moon) {
        sun.style.display = theme === "dark" ? "block" : "none";
        moon.style.display = theme === "dark" ? "none" : "block";
      }
      btn.setAttribute("aria-label", theme === "dark" ? "מעבר למצב בהיר" : "מעבר למצב כהה");
      btn.setAttribute("title", theme === "dark" ? "מעבר למצב בהיר" : "מעבר למצב כהה");
    });
  }

  applyTheme(getPreferredTheme());

  document.addEventListener("DOMContentLoaded", () => {
    applyTheme(document.documentElement.classList.contains("dark") ? "dark" : "light");

    document.querySelectorAll("[data-theme-toggle]").forEach((btn) => {
      btn.addEventListener("click", () => {
        const next = document.documentElement.classList.contains("dark") ? "light" : "dark";
        localStorage.setItem(THEME_KEY, next);
        applyTheme(next);
      });
    });

    // Showcase switcher on index.html
    const segBtns = document.querySelectorAll("[data-showcase]");
    const imgs = document.querySelectorAll(".showcase-img");
    const captionEl = document.getElementById("showcase-caption");
    const captions = {
      list_light: "תצוגת רשימה במצב בהיר — מיון מיידי לפי שם, תיקייה, גודל, תאריך שינוי וסוג",
      tiles_light: "תצוגת קוביות במצב בהיר — אייקוני מערכת חדים וסידור נקי",
      tiles_dark: "תצוגת קוביות במצב כהה — התאמה מלאה למערכת ההפעלה או החלפה בלחיצה"
    };

    if (segBtns.length) {
      segBtns.forEach((btn) => {
        btn.addEventListener("click", () => {
          const target = btn.getAttribute("data-showcase");
          segBtns.forEach((b) => b.classList.toggle("active", b === btn));
          imgs.forEach((img) => img.classList.toggle("active", img.getAttribute("data-view") === target));
          if (captionEl && captions[target]) captionEl.textContent = captions[target];
        });
      });
    }

    // Populate release data (fallback first so zero delay, then live GitHub API)
    if (document.getElementById("dl-full-btn")) {
      renderRelease(FALLBACK_RELEASE);
      fetch(`https://api.github.com/repos/${REPO}/releases/latest`, {
        headers: { Accept: "application/vnd.github+json" }
      })
        .then((r) => (r.ok ? r.json() : null))
        .then((data) => {
          if (data && data.tag_name && Array.isArray(data.assets) && data.assets.length > 0) {
            renderRelease(data);
          }
        })
        .catch(() => {});
    }

    // Copy helper & toast
    const toast = document.getElementById("toast");
    let toastTimer = null;
    function showToast(msg) {
      if (!toast) return;
      toast.textContent = msg;
      toast.classList.add("show");
      clearTimeout(toastTimer);
      toastTimer = setTimeout(() => toast.classList.remove("show"), 1800);
    }

    document.querySelectorAll("[data-copy]").forEach((el) => {
      el.addEventListener("click", () => {
        const val = el.getAttribute("data-copy");
        if (!val) return;
        navigator.clipboard?.writeText(val).then(() => showToast(`הועתק: ${val}`)).catch(() => showToast(val));
      });
    });

    // Interactive pattern tester on guide.html
    initPatternTester(showToast);

    // Active TOC highlight on guide.html
    const tocLinks = document.querySelectorAll(".toc-link");
    const blocks = document.querySelectorAll(".guide-block[id]");
    if (tocLinks.length && blocks.length && "IntersectionObserver" in window) {
      const obs = new IntersectionObserver(
        (entries) => {
          entries.forEach((entry) => {
            if (entry.isIntersecting) {
              const id = entry.target.id;
              tocLinks.forEach((l) => l.classList.toggle("active", l.getAttribute("href") === `#${id}`));
            }
          });
        },
        { rootMargin: "-20% 0px -65% 0px" }
      );
      blocks.forEach((b) => obs.observe(b));
    }
  });

  function formatBytes(bytes) {
    if (!bytes || bytes <= 0) return "";
    if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(0)} KB`;
    return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  }

  function formatDateHe(iso) {
    if (!iso) return "";
    const d = new Date(iso);
    if (isNaN(d.getTime())) return "";
    return `${String(d.getDate()).padStart(2, "0")}.${String(d.getMonth() + 1).padStart(2, "0")}.${d.getFullYear()}`;
  }

  function setText(id, val) {
    const el = document.getElementById(id);
    if (el && val) el.textContent = val;
  }

  function setLink(id, url) {
    const el = document.getElementById(id);
    if (el && url) el.href = url;
  }

  function renderRelease(rel) {
    const ver = rel.tag_name || "v1.4.6";
    const dateStr = formatDateHe(rel.published_at);
    const assets = rel.assets || [];
    const find = (re) => assets.find((a) => re.test(a.name));

    const full = find(/Full-Setup\.exe$/i);
    const portable = find(/Portable\.exe$/i);
    const lite = find(/Setup-Lite\.exe$/i);
    const runtime = find(/windowsdesktop-runtime.*\.exe$/i);

    setText("hero-version", `גרסה ${ver}`);
    setText("hero-date", dateStr ? `עודכן ${dateStr}` : "");
    setText("dl-version-label", `הגרסה העדכנית: ${ver}`);
    setLink("release-page-link", rel.html_url);
    setLink("hero-release-link", rel.html_url);

    if (full) {
      setLink("dl-full-btn", full.browser_download_url);
      setLink("hero-dl-btn", full.browser_download_url);
      setLink("nav-dl-btn", "#download");
      setText("dl-full-size", formatBytes(full.size));
      setText("dl-full-file", full.name);
      setText("hero-size", formatBytes(full.size));
    }
    if (portable) {
      setLink("dl-portable-btn", portable.browser_download_url);
      setText("dl-portable-size", formatBytes(portable.size));
      setText("dl-portable-file", portable.name);
    }
    if (lite) {
      setLink("dl-lite-btn", lite.browser_download_url);
      setText("dl-lite-size", formatBytes(lite.size));
      setText("dl-lite-file", lite.name);
    }
    if (runtime) {
      setLink("dl-runtime-btn", runtime.browser_download_url);
      setText("dl-runtime-size", formatBytes(runtime.size));
      setText("dl-runtime-file", runtime.name);
    }

    const notesEl = document.getElementById("release-notes-body");
    if (notesEl && rel.body) {
      notesEl.textContent = rel.body
        .replace(/###\s*/g, "")
        .replace(/\*\*([^*]+)\*\*/g, "$1")
        .replace(/`([^`]+)`/g, "$1")
        .trim();
    }
  }

  // Exact mirror of Bazaq's SearchEngine.cs pattern matcher
  function matchGlob(text, pat, caseSensitive) {
    let ti = 0, pi = 0, starIdx = -1, matchIdx = 0;
    const eq = (a, b) => (caseSensitive ? a === b : a.toLowerCase() === b.toLowerCase());
    while (ti < text.length) {
      if (pi < pat.length && (pat[pi] === "?" || eq(text[ti], pat[pi]))) {
        ti++; pi++;
      } else if (pi < pat.length && pat[pi] === "*") {
        starIdx = pi; matchIdx = ti; pi++;
      } else if (starIdx !== -1) {
        pi = starIdx + 1; matchIdx++; ti = matchIdx;
      } else {
        return false;
      }
    }
    while (pi < pat.length && pat[pi] === "*") pi++;
    return pi === pat.length;
  }

  function matchToken(input, rawToken, caseSensitive) {
    const hasWild = rawToken.includes("*") || rawToken.includes("?");
    if (!hasWild) {
      return caseSensitive
        ? input.includes(rawToken)
        : input.toLowerCase().includes(rawToken.toLowerCase());
    }
    if (/^\*+$/.test(rawToken)) return true;
    if (rawToken === "*.*") return input.includes(".");
    return matchGlob(input, rawToken, caseSensitive);
  }

  function initPatternTester(showToast) {
    const input = document.getElementById("tester-input");
    const regexBtn = document.getElementById("tester-regex");
    const caseBtn = document.getElementById("tester-case");
    const listEl = document.getElementById("tester-list");
    const statusEl = document.getElementById("tester-status");
    if (!input || !listEl || !statusEl) return;

    const samples = [
      { name: "דוח_שנתי_2025.pdf", ext: "PDF" },
      { name: "דוח_שנתי_2026.pdf", ext: "PDF" },
      { name: "חשבונית_104.pdf", ext: "PDF" },
      { name: "חשבונית_2026_ספק.pdf", ext: "PDF" },
      { name: "סיכום_פגישה.docx", ext: "DOCX" },
      { name: "תקציב_משפחתי.xlsx", ext: "XLSX" },
      { name: "טיול_בגליל_01.jpg", ext: "JPG" },
      { name: "IMG_2026_01.JPG", ext: "JPG" },
      { name: "רקע_כחול.png", ext: "PNG" },
      { name: "logo.svg", ext: "SVG" },
      { name: "סרטון_קצר.mp4", ext: "MP4" },
      { name: "קטע_נגינה.mp3", ext: "MP3" },
      { name: "archive_2025.zip", ext: "ZIP" },
      { name: "backup_2026.rar", ext: "RAR" },
      { name: "config.json", ext: "JSON" },
      { name: "README", ext: "— " }
    ];

    let useRegex = false;
    let caseSens = false;

    function run() {
      const q = input.value;
      statusEl.classList.remove("error");

      let regex = null;
      if (useRegex && q.trim().length > 0) {
        try {
          regex = new RegExp(q, caseSens ? "" : "i");
        } catch (err) {
          statusEl.textContent = `ביטוי רגולרי לא תקין: ${err.message}`;
          statusEl.classList.add("error");
          listEl.innerHTML = samples
            .map((s) => `<div class="tester-item dim"><span class="ltr">${escapeHtml(s.name)}</span><span class="tester-item-ext">${s.ext}</span></div>`)
            .join("");
          return;
        }
      }

      const tokens = !useRegex
        ? q.split(" ").map((t) => t.trim()).filter(Boolean)
        : [];

      let hits = 0;
      const html = samples
        .map((s) => {
          let ok = true;
          if (q.trim().length === 0) {
            ok = true;
          } else if (useRegex) {
            ok = regex.test(s.name);
          } else {
            ok = tokens.every((tok) => matchToken(s.name, tok, caseSens));
          }
          if (ok) hits++;
          const cls = q.trim().length === 0 ? "" : ok ? "matched" : "dim";
          return `<div class="tester-item ${cls}"><span class="ltr">${escapeHtml(s.name)}</span><span class="tester-item-ext">${s.ext}</span></div>`;
        })
        .join("");

      listEl.innerHTML = html;
      statusEl.textContent = q.trim().length === 0
        ? `הקלידו תבנית כדי לבדוק התאמה על ${samples.length} קובצי דוגמה.`
        : `נמצאו ${hits} מתוך ${samples.length} קבצים (${useRegex ? "מצב Regex .*" : "מצב תווים כלליים"} · ${caseSens ? "תלוי רישיות Aa" : "לא תלוי רישיות"})`;
    }

    regexBtn.addEventListener("click", () => {
      useRegex = !useRegex;
      regexBtn.classList.toggle("active", useRegex);
      run();
    });

    caseBtn.addEventListener("click", () => {
      caseSens = !caseSens;
      caseBtn.classList.toggle("active", caseSens);
      run();
    });

    input.addEventListener("input", run);

    document.querySelectorAll("[data-try-pattern]").forEach((btn) => {
      btn.addEventListener("click", () => {
        const pat = btn.getAttribute("data-try-pattern") || "";
        const isRx = btn.getAttribute("data-try-regex") === "true";
        const isCs = btn.getAttribute("data-try-case") === "true";
        useRegex = isRx;
        caseSens = isCs;
        regexBtn.classList.toggle("active", useRegex);
        caseBtn.classList.toggle("active", caseSens);
        input.value = pat;
        run();
        input.scrollIntoView({ behavior: "smooth", block: "center" });
        input.focus({ preventScroll: true });
        showToast("התבנית נטענה לאזור הבדיקה");
      });
    });

    run();
  }

  function escapeHtml(s) {
    return s.replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  }
})();
