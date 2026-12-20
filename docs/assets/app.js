(function () {
  const REPO = "Tzadikvtovlo/Bazaq";
  const FALLBACK_RELEASE = {
    tag_name: "v1.4.7",
    published_at: "2026-12-19T23:18:44Z",
    html_url: "https://github.com/Tzadikvtovlo/Bazaq/releases/tag/v1.4.7",
    body: "גרסה v1.4.7 — נוספה הורדת ברירת מחדל קלה שמאפשרת לבחור בין התקנה קבועה במחשב לבין יצירת קובץ נייד יחיד (ללא צירוף .NET 10), לצד סגירה מיידית, אייקונים חדים בתצוגת קוביות וכפתורי אייקון נקיים למצב בהיר/כהה/מערכת.",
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

  // Default to crisp luminous LIGHT mode; user can toggle freely anytime
  const THEME_KEY = "bazaq_site_theme_v4";
  function getInitialTheme() {
    try {
      const saved = localStorage.getItem(THEME_KEY);
      if (saved === "light" || saved === "dark") return saved;
    } catch (_) {}
    return "light";
  }

  function applyTheme(theme) {
    const isDark = theme === "dark";
    document.documentElement.classList.toggle("dark", isDark);
    document.querySelectorAll("[data-theme-toggle]").forEach((btn) => {
      btn.setAttribute("aria-label", isDark ? "מעבר למצב בהיר" : "מעבר למצב כהה");
      btn.setAttribute("title", isDark ? "מעבר למצב בהיר" : "מעבר למצב כהה");
    });
    // Sync showcase default naturally only if called interactively
  }

  function setThemeAndSave(theme) {
    try { localStorage.setItem(THEME_KEY, theme); } catch (_) {}
    applyTheme(theme);
  }

  applyTheme(getInitialTheme());

  document.addEventListener("DOMContentLoaded", () => {
    const currentTheme = document.documentElement.classList.contains("dark") ? "dark" : "light";
    applyTheme(currentTheme);

    // Header pill toggle (flips light <-> dark)
    document.querySelectorAll("[data-theme-toggle]").forEach((btn) => {
      btn.addEventListener("click", () => {
        const next = document.documentElement.classList.contains("dark") ? "light" : "dark";
        setThemeAndSave(next);
        if (window.__setBazaqShowcase) {
          window.__setBazaqShowcase(next === "dark" ? "tiles_dark" : "list_light");
        }
      });
    });

    // Direct Light / Dark buttons inside Bento theme card
    document.querySelectorAll("[data-set-theme]").forEach((btn) => {
      btn.addEventListener("click", () => {
        const target = btn.getAttribute("data-set-theme");
        if (target === "light" || target === "dark") {
          setThemeAndSave(target);
          if (window.__setBazaqShowcase) {
            window.__setBazaqShowcase(target === "dark" ? "tiles_dark" : "list_light");
          }
        }
      });
    });

    // Showcase switcher
    const segBtns = document.querySelectorAll("[data-showcase]");
    const imgs = document.querySelectorAll(".showcase-img");
    const captionEl = document.getElementById("showcase-caption");
    const captions = {
      list_light: "תצוגת רשימה במצב בהיר — מיון בלחיצה לפי שם, תיקייה, גודל, תאריך או סוג",
      tiles_light: "תצוגת קוביות במצב בהיר — אייקונים גדולים וחדים לזיהוי מהיר של כל קובץ",
      tiles_dark: "תצוגת קוביות במצב כהה — נוח לעיניים, עם התאמה אוטומטית למצב המערכת"
    };
    function setShowcase(target) {
      segBtns.forEach((b) => b.classList.toggle("active", b.getAttribute("data-showcase") === target));
      imgs.forEach((img) => img.classList.toggle("active", img.getAttribute("data-view") === target));
      if (captionEl && captions[target]) captionEl.textContent = captions[target];
    }
    window.__setBazaqShowcase = setShowcase;
    if (segBtns.length) {
      segBtns.forEach((btn) => btn.addEventListener("click", () => setShowcase(btn.getAttribute("data-showcase"))));
      setShowcase(currentTheme === "dark" ? "tiles_dark" : "list_light");
    }

    // Subtle scroll-linked 3D perspective flatten on Hero App Stage
    const frame = document.getElementById("stage-frame");
    const prefersReduced = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    if (frame && !prefersReduced) {
      let ticking = false;
      const updateStage = () => {
        const y = Math.min(window.scrollY || 0, 520);
        const p = 1 - y / 520;
        frame.style.setProperty("--tilt", `${(p * 6.5).toFixed(2)}deg`);
        frame.style.setProperty("--scale", (0.97 + (1 - p) * 0.03).toFixed(4));
        ticking = false;
      };
      updateStage();
      window.addEventListener("scroll", () => {
        if (!ticking) {
          requestAnimationFrame(updateStage);
          ticking = true;
        }
      }, { passive: true });
    }

    // Cursor-tracking spotlight sheen on .spot-card
    if (!prefersReduced) {
      document.querySelectorAll(".spot-card").forEach((card) => {
        card.addEventListener("pointermove", (e) => {
          const r = card.getBoundingClientRect();
          card.style.setProperty("--mx", `${e.clientX - r.left}px`);
          card.style.setProperty("--my", `${e.clientY - r.top}px`);
        });
      });
    }

    // Interactive Light/Dark Comparison Slider
    const compare = document.getElementById("theme-compare");
    const knob = document.getElementById("compare-knob");
    if (compare) {
      let dragging = false;
      let pct = 50;
      const setSplit = (p) => {
        pct = Math.max(4, Math.min(96, p));
        compare.style.setProperty("--split", `${pct.toFixed(2)}%`);
        if (knob) knob.setAttribute("aria-valuenow", String(Math.round(pct)));
      };
      const updateFromClientX = (clientX) => {
        const rect = compare.getBoundingClientRect();
        if (!rect.width) return;
        setSplit(((clientX - rect.left) / rect.width) * 100);
      };
      compare.addEventListener("pointerdown", (e) => {
        dragging = true;
        compare.setPointerCapture?.(e.pointerId);
        updateFromClientX(e.clientX);
      });
      compare.addEventListener("pointermove", (e) => { if (dragging) updateFromClientX(e.clientX); });
      const stop = () => { dragging = false; };
      compare.addEventListener("pointerup", stop);
      compare.addEventListener("pointercancel", stop);
      if (knob) {
        knob.addEventListener("keydown", (e) => {
          if (e.key === "ArrowLeft") setSplit(pct - 5);
          else if (e.key === "ArrowRight") setSplit(pct + 5);
        });
      }
      setSplit(50);
    }

    // Scroll reveal
    const reveals = document.querySelectorAll(".reveal");
    if (reveals.length && "IntersectionObserver" in window) {
      const obs = new IntersectionObserver(
        (entries) => {
          entries.forEach((en) => {
            if (en.isIntersecting) {
              en.target.classList.add("in-view");
              obs.unobserve(en.target);
            }
          });
        },
        { threshold: 0.08, rootMargin: "0px 0px -28px 0px" }
      );
      reveals.forEach((el) => obs.observe(el));
    } else {
      reveals.forEach((el) => el.classList.add("in-view"));
    }

    // Auto-load latest release from GitHub API
    if (document.getElementById("dl-default-btn")) {
      renderRelease(FALLBACK_RELEASE);
      fetch(`https://api.github.com/repos/${REPO}/releases/latest`, {
        headers: { Accept: "application/vnd.github+json" }
      })
        .then((r) => (r.ok ? r.json() : Promise.reject()))
        .then((data) => { if (data && data.tag_name) renderRelease(data); })
        .catch(() => {});
    }

    // Toast
    const toastEl = document.getElementById("toast");
    let toastTimer = null;
    function showToast(msg) {
      if (!toastEl) return;
      toastEl.textContent = msg;
      toastEl.classList.add("show");
      clearTimeout(toastTimer);
      toastTimer = setTimeout(() => toastEl.classList.remove("show"), 1900);
    }

    document.querySelectorAll("[data-copy]").forEach((btn) => {
      btn.addEventListener("click", () => {
        const text = btn.getAttribute("data-copy") || "";
        if (navigator.clipboard && navigator.clipboard.writeText) {
          navigator.clipboard.writeText(text).then(() => showToast(`הועתק: ${text}`)).catch(() => showToast(text));
        } else {
          showToast(text);
        }
      });
    });

    initSearchSandbox(showToast);

    // Guide TOC Scroll Spy
    const tocLinks = document.querySelectorAll(".toc-link");
    const blocks = document.querySelectorAll(".guide-block[id]");
    if (tocLinks.length && blocks.length && "IntersectionObserver" in window) {
      const obs = new IntersectionObserver(
        (entries) => {
          entries.forEach((entry) => {
            if (entry.isIntersecting) {
              const id = entry.target.getAttribute("id");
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

  function matchGlob(text, pat, caseSensitive) {
    let ti = 0, pi = 0, starIdx = -1, matchIdx = 0;
    const eq = (a, b) => (caseSensitive ? a === b : a.toLowerCase() === b.toLowerCase());
    while (ti < text.length) {
      if (pi < pat.length && (pat[pi] === "?" || eq(text[ti], pat[pi]))) { ti++; pi++; }
      else if (pi < pat.length && pat[pi] === "*") { starIdx = pi; matchIdx = ti; pi++; }
      else if (starIdx !== -1) { pi = starIdx + 1; matchIdx++; ti = matchIdx; }
      else return false;
    }
    while (pi < pat.length && pat[pi] === "*") pi++;
    return pi === pat.length;
  }

  function matchToken(input, rawToken, caseSensitive) {
    const hasWild = rawToken.includes("*") || rawToken.includes("?");
    if (!hasWild) return caseSensitive ? input.includes(rawToken) : input.toLowerCase().includes(rawToken.toLowerCase());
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
        try { regex = new RegExp(q, caseSens ? "" : "i"); }
        catch (_) {
          statusEl.textContent = "הביטוי לא תקין — בדקו שסגרתם סוגריים ושהתחביר נכון.";
          statusEl.classList.add("error");
          listEl.innerHTML = samples.map((s) => `<div class="demo-item dim"><span class="ltr">${escapeHtml(s.name)}</span><span class="demo-ext">${s.ext}</span></div>`).join("");
          return;
        }
      }
      const tokens = !useRegex ? q.split(" ").map((t) => t.trim()).filter(Boolean) : [];
      let hits = 0;
      listEl.innerHTML = samples.map((s) => {
        let ok = true;
        if (q.trim().length > 0) ok = useRegex ? regex.test(s.name) : tokens.every((tok) => matchToken(s.name, tok, caseSens));
        if (ok) hits++;
        const cls = q.trim().length === 0 ? "" : ok ? "matched" : "dim";
        return `<div class="demo-item ${cls}"><span class="ltr">${escapeHtml(s.name)}</span><span class="demo-ext">${s.ext}</span></div>`;
      }).join("");

      statusEl.textContent = q.trim().length === 0
        ? `נסו להקליד מילה או לבחור דוגמה למעלה (${samples.length} קבצים לדוגמה).`
        : `נמצאו ${hits} מתוך ${samples.length} קבצים${useRegex ? " · מצב מתקדם (Regex)" : ""}${caseSens ? " · התחשבות באותיות גדולות/קטנות" : ""}`;
    }

    regexBtn?.addEventListener("click", () => { useRegex = !useRegex; regexBtn.classList.toggle("active", useRegex); run(); });
    caseBtn?.addEventListener("click", () => { caseSens = !caseSens; caseBtn.classList.toggle("active", caseSens); run(); });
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
