(function () {
  const REPO = "Tzadikvtovlo/Bazaq";
  const FALLBACK_RELEASE = {
    tag_name: "v1.4.7",
    published_at: "2026-12-19T23:10:00Z",
    html_url: "https://github.com/Tzadikvtovlo/Bazaq/releases/tag/v1.4.7",
    body: "גרסה v1.4.7 — נוספה הורדת ברירת מחדל קלה שמאפשרת לבחור בין התקנה קבועה במחשב לבין יצירת קובץ נייד (בלי לכלול את .NET 10), יחד עם כל השיפורים האחרונים: סגירה מיידית, אייקונים חדים בתצוגת קוביות, וכפתורי אייקון נקיים למצב בהיר/כהה/מערכת.",
    assets: [
      {
        name: "Bazaq-v1.4.7-Setup.exe",
        size: 2262470,
        browser_download_url: "https://github.com/Tzadikvtovlo/Bazaq/releases/download/v1.4.7/Bazaq-v1.4.7-Setup.exe"
      },
      {
        name: "Bazaq-v1.4.7-Full-Setup.exe",
        size: 62288292,
        browser_download_url: "https://github.com/Tzadikvtovlo/Bazaq/releases/download/v1.4.7/Bazaq-v1.4.7-Full-Setup.exe"
      },
      {
        name: "Bazaq-v1.4.7-Portable.exe",
        size: 512149,
        browser_download_url: "https://github.com/Tzadikvtovlo/Bazaq/releases/download/v1.4.7/Bazaq-v1.4.7-Portable.exe"
      },
      {
        name: "windowsdesktop-runtime-10.0-win-x64.exe",
        size: 60025416,
        browser_download_url: "https://github.com/Tzadikvtovlo/Bazaq/releases/download/v1.4.7/windowsdesktop-runtime-10.0-win-x64.exe"
      }
    ]
  };

  // Theme (default to Obsidian Dark for maximum polish, user can toggle freely)
  const THEME_KEY = "bazaq_site_theme_v2";
  function getInitialTheme() {
    try {
      const saved = localStorage.getItem(THEME_KEY);
      if (saved === "light" || saved === "dark") return saved;
    } catch (_) {}
    return "dark";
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
      btn.setAttribute("aria-label", theme === "dark" ? "מעבר לתצוגה בהירה" : "מעבר לתצוגה כהה");
      btn.setAttribute("title", theme === "dark" ? "מעבר לתצוגה בהירה" : "מעבר לתצוגה כהה");
    });
  }

  applyTheme(getInitialTheme());

  document.addEventListener("DOMContentLoaded", () => {
    applyTheme(document.documentElement.classList.contains("dark") ? "dark" : "light");

    document.querySelectorAll("[data-theme-toggle]").forEach((btn) => {
      btn.addEventListener("click", () => {
        const next = document.documentElement.classList.contains("dark") ? "light" : "dark";
        try { localStorage.setItem(THEME_KEY, next); } catch (_) {}
        applyTheme(next);
      });
    });

    // Showcase switcher (default dark tiles in dark theme, light list in light theme)
    const segBtns = document.querySelectorAll("[data-showcase]");
    const imgs = document.querySelectorAll(".showcase-img");
    const captionEl = document.getElementById("showcase-caption");
    const captions = {
      list_light: "תצוגת רשימה במצב בהיר — מיון בלחיצה לפי שם, תיקייה, גודל, תאריך או סוג",
      tiles_light: "תצוגת קוביות במצב בהיר — אייקונים חדים וגדולים שמקלים לזהות כל קובץ",
      tiles_dark: "תצוגת קוביות במצב כהה — נוח לעיניים, מותאם אוטומטית למצב המערכת"
    };

    function setShowcase(target) {
      segBtns.forEach((b) => b.classList.toggle("active", b.getAttribute("data-showcase") === target));
      imgs.forEach((img) => img.classList.toggle("active", img.getAttribute("data-view") === target));
      if (captionEl && captions[target]) captionEl.textContent = captions[target];
    }

    if (segBtns.length) {
      segBtns.forEach((btn) => {
        btn.addEventListener("click", () => setShowcase(btn.getAttribute("data-showcase")));
      });
      setShowcase(document.documentElement.classList.contains("dark") ? "tiles_dark" : "list_light");
    }

    // Subtle scroll-linked perspective flatten on hero product frame
    const frame = document.getElementById("showcase-frame");
    const prefersReduced = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    if (frame && !prefersReduced) {
      const updateTilt = () => {
        const y = Math.min(window.scrollY || 0, 520);
        const p = 1 - y / 520;
        const tilt = (p * 5.5).toFixed(2);
        const scale = (0.975 + (1 - p) * 0.025).toFixed(4);
        frame.style.setProperty("--stage-tilt", `${tilt}deg`);
        frame.style.setProperty("--stage-scale", `${scale}`);
      };
      updateTilt();
      window.addEventListener("scroll", updateTilt, { passive: true });
    }

    // Gentle scroll reveal
    const reveals = document.querySelectorAll(".reveal");
    if (reveals.length && !prefersReduced && "IntersectionObserver" in window) {
      const revObs = new IntersectionObserver(
        (entries) => {
          entries.forEach((entry) => {
            if (entry.isIntersecting) {
              entry.target.classList.add("in-view");
              revObs.unobserve(entry.target);
            }
          });
        },
        { threshold: 0.08, rootMargin: "0px 0px -40px 0px" }
      );
      reveals.forEach((el) => revObs.observe(el));
    } else {
      reveals.forEach((el) => el.classList.add("in-view"));
    }

    // Live release loader from GitHub Releases API (auto-updates on every new release)
    if (document.getElementById("dl-default-btn")) {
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

    // Copy & toast helper
    const toast = document.getElementById("toast");
    let toastTimer = null;
    function showToast(msg) {
      if (!toast) return;
      toast.textContent = msg;
      toast.classList.add("show");
      clearTimeout(toastTimer);
      toastTimer = setTimeout(() => toast.classList.remove("show"), 1900);
    }

    document.querySelectorAll("[data-copy]").forEach((el) => {
      el.addEventListener("click", () => {
        const val = el.getAttribute("data-copy");
        if (!val) return;
        navigator.clipboard?.writeText(val).then(() => showToast(`הועתק: ${val}`)).catch(() => showToast(val));
      });
    });

    // Live search sandbox (works on both index.html and guide.html!)
    initSearchSandbox(showToast);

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
    if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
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
    const ver = rel.tag_name || "v1.4.7";
    const dateStr = formatDateHe(rel.published_at);
    const assets = rel.assets || [];

    // Default download: Lite Choice Setup (Bazaq-vX.Y.Z-Setup.exe), fallback to Setup-Lite if missing on older tags
    const choiceSetup =
      assets.find((a) => /^Bazaq-v[\d.]+-Setup\.exe$/i.test(a.name)) ||
      assets.find((a) => /-Setup\.exe$/i.test(a.name) && !/-Full-Setup\.exe$/i.test(a.name)) ||
      assets.find((a) => /-Setup-Lite\.exe$/i.test(a.name));
    const full = assets.find((a) => /-Full-Setup\.exe$/i.test(a.name));
    const portable = assets.find((a) => /-Portable\.exe$/i.test(a.name));
    const runtime = assets.find((a) => /windowsdesktop-runtime.*\.exe$/i.test(a.name));

    setText("hero-version", `גרסה ${ver}`);
    setText("hero-date", dateStr ? `עודכן ${dateStr}` : "");
    setText("dl-version-label", `גרסה עדכנית: ${ver}`);
    setLink("release-page-link", rel.html_url);
    setLink("hero-release-link", rel.html_url);

    if (choiceSetup) {
      setLink("dl-default-btn", choiceSetup.browser_download_url);
      setLink("hero-dl-btn", choiceSetup.browser_download_url);
      setText("dl-default-size", formatBytes(choiceSetup.size));
      setText("dl-default-file", choiceSetup.name);
      setText("hero-size", formatBytes(choiceSetup.size));
    }
    if (full) {
      setLink("dl-full-btn", full.browser_download_url);
      setText("dl-full-size", formatBytes(full.size));
      setText("dl-full-file", full.name);
    }
    if (portable) {
      setLink("dl-portable-btn", portable.browser_download_url);
      setText("dl-portable-size", formatBytes(portable.size));
      setText("dl-portable-file", portable.name);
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

  // Exact match logic mirroring Bazaq's SearchEngine.cs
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

  function initSearchSandbox(showToast) {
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
      { name: "README", ext: "—" }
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
          statusEl.textContent = "הביטוי לא תקין — בדקו שסגרתם סוגריים ושהתחביר נכון.";
          statusEl.classList.add("error");
          listEl.innerHTML = samples
            .map((s) => `<div class="demo-item dim"><span class="ltr">${escapeHtml(s.name)}</span><span class="demo-ext">${s.ext}</span></div>`)
            .join("");
          return;
        }
      }

      const tokens = !useRegex ? q.split(" ").map((t) => t.trim()).filter(Boolean) : [];
      let hits = 0;
      listEl.innerHTML = samples
        .map((s) => {
          let ok = true;
          if (q.trim().length > 0) {
            ok = useRegex ? regex.test(s.name) : tokens.every((tok) => matchToken(s.name, tok, caseSens));
          }
          if (ok) hits++;
          const cls = q.trim().length === 0 ? "" : ok ? "matched" : "dim";
          return `<div class="demo-item ${cls}"><span class="ltr">${escapeHtml(s.name)}</span><span class="demo-ext">${s.ext}</span></div>`;
        })
        .join("");

      statusEl.textContent = q.trim().length === 0
        ? `נסו להקליד מילה או לבחור דוגמה למעלה (${samples.length} קבצים לדוגמה).`
        : `נמצאו ${hits} מתוך ${samples.length} קבצים${useRegex ? " · מצב מתקדם (Regex)" : ""}${caseSens ? " · התחשבות באותיות גדולות/קטנות" : ""}`;
    }

    regexBtn?.addEventListener("click", () => {
      useRegex = !useRegex;
      regexBtn.classList.toggle("active", useRegex);
      run();
    });

    caseBtn?.addEventListener("click", () => {
      caseSens = !caseSens;
      caseBtn.classList.toggle("active", caseSens);
      run();
    });

    input.addEventListener("input", run);

    document.querySelectorAll("[data-try-pattern]").forEach((btn) => {
      btn.addEventListener("click", () => {
        const pat = btn.getAttribute("data-try-pattern") || "";
        useRegex = btn.getAttribute("data-try-regex") === "true";
        caseSens = btn.getAttribute("data-try-case") === "true";
        regexBtn?.classList.toggle("active", useRegex);
        caseBtn?.classList.toggle("active", caseSens);
        input.value = pat;
        run();
        if (btn.getAttribute("data-no-scroll") !== "true") {
          input.scrollIntoView({ behavior: "smooth", block: "center" });
          input.focus({ preventScroll: true });
          showToast("הדוגמה נטענה לבדיקה");
        }
      });
    });

    run();
  }

  function escapeHtml(s) {
    return s.replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  }
})();
