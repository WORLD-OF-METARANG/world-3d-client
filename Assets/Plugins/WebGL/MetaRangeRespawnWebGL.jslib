// MetaRange respawn panel WebGL bridge (link copy + link/QR download).
//
// Why a DOM listener? navigator.clipboard.writeText and browser downloads need a real DOM user gesture.
// Unity Button.onClick runs in a later frame, after the DOM event handler has already returned, so the
// transient activation may be missing and clipboard.writeText can reject (or hang).
// Therefore the bridge listens to real DOM "click" events on the Unity canvas (capture phase), hit-tests the
// pointer against the button hot rectangles pushed by C# (Unity screen pixels), performs the action right
// inside the DOM event handler, and reports the final result back to C# via SendMessage(owner,
// "OnWebGLRespawnResult", "action|result"). When Unity's onClick fires right afterwards, the C# request
// function sees that the DOM gesture already handled that action and returns 0 (dedupe, no double action).
// If no DOM gesture handled the click (e.g. the Unity onClick still runs directly), the request function
// performs the action itself and still reports the result through the same SendMessage callback.

var Lib_MetaRangeRespawnWebGL = {
  // Shared state + helpers. autoAddDeps emits this object as the global `MetaRangeRespawnWebGL`.
  $MetaRangeRespawnWebGL: {
    CLIPBOARD_TIMEOUT_MS: 1500,
    DRAG_CANCEL_SQ_PX: 144, // 12 CSS px: clicks that moved further are drags (Unity suppresses onClick too)

    state: null,

    getState: function () {
      if (!this.state) {
        this.state = {
          installed: false,
          owner: "",
          link: "",
          txtFileName: "",
          qrBase64: "",
          unityWidth: 0,
          unityHeight: 0,
          hotRects: [],
          hotRectsKey: "",
          downAt: 0,
          downX: 0,
          downY: 0,
          // One-shot flags: a DOM gesture already ran this action; the matching Unity onClick must not repeat it.
          handled: { copy: false, downloadLink: false, downloadQr: false }
        };
      }
      return this.state;
    },

    getCanvas: function () {
      if (typeof Module !== "undefined" && Module && Module.canvas) return Module.canvas;
      return document.getElementById("unity-canvas");
    },

    install: function () {
      var st = this.getState();
      if (st.installed) return;
      if (typeof window === "undefined" || typeof document === "undefined") return;
      st.installed = true;
      var self = this;
      // Capture phase on window runs before Unity's own canvas listeners. We never call preventDefault or
      // stopPropagation, so Unity still receives the click and runs Button.onClick as usual.
      window.addEventListener("pointerdown", function (event) {
        try {
          if (!event) return;
          if (event.button !== 0 && event.pointerType === "mouse") return;
          var canvas = self.getCanvas();
          if (!canvas || event.target !== canvas) return;
          st.downAt = Date.now();
          st.downX = event.clientX;
          st.downY = event.clientY;
        } catch (e) { }
      }, true);
      window.addEventListener("click", function (event) {
        self.onDomClick(event);
      }, true);
    },

    sendToUnity: function (ownerName, method, payload) {
      try {
        if (typeof SendMessage === "function") {
          SendMessage(ownerName, method, payload);
          return;
        }
        if (typeof Module !== "undefined" && Module && typeof Module.SendMessage === "function") {
          Module.SendMessage(ownerName, method, payload);
          return;
        }
        if (typeof unityInstance !== "undefined" && unityInstance && typeof unityInstance.SendMessage === "function") {
          unityInstance.SendMessage(ownerName, method, payload);
        }
      } catch (e) {
        if (typeof console !== "undefined" && console.warn) {
          console.warn("[MetaRange] SendMessage failed: " + e);
        }
      }
    },

    // Report the final result of an action back to C# on the next macrotask (outside the DOM event dispatch).
    // The owner check drops stale reports if the panel was destroyed or re-created in the meantime.
    report: function (ownerName, action, result) {
      var self = this;
      var payload = String(action) + "|" + String(result);
      if (!ownerName) return;
      window.setTimeout(function () {
        var st = self.getState();
        if (!st.owner || st.owner !== ownerName) return;
        self.sendToUnity(ownerName, "OnWebGLRespawnResult", payload);
      }, 0);
    },

    // Returns true exactly once when the DOM gesture already performed this action.
    consumeHandled: function (action) {
      var st = this.getState();
      if (st.handled[action]) {
        st.handled[action] = false;
        return true;
      }
      return false;
    },

    promptManualCopy: function (link, ownerName, action) {
      var answer = null;
      try {
        answer = window.prompt(
          "کپی خودکار ممکن نشد — لینک انتخاب شده است؛ Ctrl+C را بزنید و OK را انتخاب کنید:",
          link
        );
      } catch (e) {
        answer = null;
      }
      if (answer === null || typeof answer === "undefined") {
        this.report(ownerName, action, "cancelled");
      } else {
        // The user closed the prompt with OK; we still cannot verify that Ctrl+C really happened,
        // so this is reported as "manual" (never as "ok").
        this.report(ownerName, action, "manual");
      }
    },

    doCopy: function (link, ownerName) {
      var self = this;
      if (!link) {
        this.report(ownerName, "copy", "failed");
        return;
      }
      var clipboard = (typeof navigator !== "undefined" && navigator) ? navigator.clipboard : null;
      if (!clipboard || typeof clipboard.writeText !== "function") {
        this.promptManualCopy(link, ownerName, "copy");
        return;
      }

      var settled = false;
      var timer = 0;
      var finish = function (result) {
        if (settled) return;
        settled = true;
        if (timer) {
          try { window.clearTimeout(timer); } catch (e) { }
        }
        if (result === "ok") {
          self.report(ownerName, "copy", "ok");
        } else {
          // writeText rejected or never settled (e.g. document not focused) -> manual fallback.
          self.promptManualCopy(link, ownerName, "copy");
        }
      };

      try {
        timer = window.setTimeout(function () { finish("timeout"); }, self.CLIPBOARD_TIMEOUT_MS);
        var promise = clipboard.writeText(link);
        if (promise && typeof promise.then === "function") {
          promise.then(function () { finish("ok"); }, function () { finish("failed"); });
        } else {
          // Unknown result (writeText did not return a promise): never claim success, fall back to manual copy.
          finish("failed");
        }
      } catch (e) {
        finish("failed");
      }
    },

    triggerDownload: function (blob, fileName) {
      var url = URL.createObjectURL(blob);
      var link = document.createElement("a");
      link.href = url;
      link.download = fileName;
      link.rel = "noopener";
      link.style.display = "none";
      document.body.appendChild(link);
      try {
        link.click();
      } finally {
        // Keep the blob alive long enough for the browser to start the download.
        window.setTimeout(function () {
          try {
            if (link.parentNode) link.parentNode.removeChild(link);
            URL.revokeObjectURL(url);
          } catch (e) { }
        }, 1500);
      }
    },

    doDownloadLink: function (link, fileName, ownerName) {
      try {
        if (!link) {
          this.report(ownerName, "downloadLink", "failed");
          return;
        }
        var name = fileName || "spawn_link.txt";
        // Single line, UTF-8 without BOM (Blob encodes JS strings as UTF-8; Persian names work).
        var blob = new Blob([link], { type: "text/plain;charset=utf-8" });
        this.triggerDownload(blob, name);
        this.report(ownerName, "downloadLink", "ok");
      } catch (e) {
        this.report(ownerName, "downloadLink", "failed");
      }
    },

    doDownloadQr: function (qrBase64, ownerName) {
      try {
        if (!qrBase64) {
          this.report(ownerName, "downloadQr", "noqr");
          return;
        }
        var binary = atob(qrBase64);
        var bytes = new Uint8Array(binary.length);
        for (var i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
        var blob = new Blob([bytes], { type: "image/png" });
        this.triggerDownload(blob, "qr_spawn.png");
        this.report(ownerName, "downloadQr", "ok");
      } catch (e) {
        this.report(ownerName, "downloadQr", "failed");
      }
    },

    onDomClick: function (event) {
      var st = this.getState();
      if (!event || !st.owner || !st.hotRects || st.hotRects.length === 0) return;
      if (event.button !== 0) return;

      var canvas = this.getCanvas();
      if (!canvas || event.target !== canvas) return;

      // Ignore drag-like gestures (e.g. scrolling the panel starting on a button).
      if (st.downAt) {
        var dx = event.clientX - st.downX;
        var dy = event.clientY - st.downY;
        st.downAt = 0;
        if ((dx * dx + dy * dy) > this.DRAG_CANCEL_SQ_PX) return;
      }

      var bounds = canvas.getBoundingClientRect();
      if (!bounds || bounds.width <= 0 || bounds.height <= 0) return;
      if (st.unityWidth <= 0 || st.unityHeight <= 0) return;

      // DOM client coordinates -> Unity screen pixels (bottom-left origin, same space as the hot rects).
      var ux = (event.clientX - bounds.left) * st.unityWidth / bounds.width;
      var uy = (1 - (event.clientY - bounds.top) / bounds.height) * st.unityHeight;
      if (ux < 0 || uy < 0 || ux > st.unityWidth || uy > st.unityHeight) return;

      var action = null;
      for (var i = 0; i < st.hotRects.length; i++) {
        var r = st.hotRects[i];
        if (ux >= r.x && ux <= r.x + r.w && uy >= r.y && uy <= r.y + r.h) {
          action = r.action;
          break;
        }
      }
      if (!action) return;

      // Mark as handled by the real DOM gesture before running anything (prompt blocks synchronously).
      st.handled[action] = true;
      var owner = st.owner;
      if (action === "copy") {
        this.doCopy(st.link, owner);
      } else if (action === "downloadLink") {
        this.doDownloadLink(st.link, st.txtFileName, owner);
      } else if (action === "downloadQr") {
        this.doDownloadQr(st.qrBase64, owner);
      }
    }
  },

  MetaRangeRespawnConfigure: function (ownerPtr) {
    var owner = UTF8ToString(ownerPtr);
    var lib = MetaRangeRespawnWebGL;
    lib.install();
    var st = lib.getState();
    if (st.owner !== owner) {
      st.handled.copy = false;
      st.handled.downloadLink = false;
      st.handled.downloadQr = false;
    }
    st.owner = owner;
  },

  MetaRangeRespawnDetach: function (ownerPtr) {
    var owner = UTF8ToString(ownerPtr);
    var st = MetaRangeRespawnWebGL.getState();
    if (st.owner !== owner) return;
    st.owner = "";
    st.link = "";
    st.txtFileName = "";
    st.qrBase64 = "";
    st.hotRects = [];
    st.hotRectsKey = "";
    st.downAt = 0;
    st.handled.copy = false;
    st.handled.downloadLink = false;
    st.handled.downloadQr = false;
  },

  MetaRangeRespawnSetLink: function (linkPtr, fileNamePtr) {
    var st = MetaRangeRespawnWebGL.getState();
    st.link = linkPtr ? UTF8ToString(linkPtr) : "";
    st.txtFileName = fileNamePtr ? UTF8ToString(fileNamePtr) : "";
  },

  MetaRangeRespawnSetQr: function (base64Ptr) {
    var st = MetaRangeRespawnWebGL.getState();
    st.qrBase64 = base64Ptr ? UTF8ToString(base64Ptr) : "";
  },

  // rectsCsv: "action,x,y,w,h;action,x,y,w,h" in Unity screen pixels (origin bottom-left).
  MetaRangeRespawnSetHotRects: function (unityWidth, unityHeight, rectsPtr) {
    var st = MetaRangeRespawnWebGL.getState();
    st.unityWidth = unityWidth | 0;
    st.unityHeight = unityHeight | 0;
    var csv = rectsPtr ? UTF8ToString(rectsPtr) : "";
    if (csv === st.hotRectsKey) return;
    st.hotRectsKey = csv;
    var rects = [];
    if (csv) {
      var parts = csv.split(";");
      for (var i = 0; i < parts.length; i++) {
        var f = parts[i].split(",");
        if (f.length !== 5) continue;
        var x = parseInt(f[1], 10);
        var y = parseInt(f[2], 10);
        var w = parseInt(f[3], 10);
        var h = parseInt(f[4], 10);
        if (!isFinite(x) || !isFinite(y) || !isFinite(w) || !isFinite(h) || w <= 0 || h <= 0) continue;
        rects.push({ action: f[0], x: x, y: y, w: w, h: h });
      }
    }
    st.hotRects = rects;
  },

  // Request functions called from Unity Button.onClick. Return 1 if this call started the action directly
  // (the final result arrives later via OnWebGLRespawnResult), or 0 if the DOM gesture already handled it
  // (so C# must not touch the status; the result callback will set it).
  MetaRangeRespawnRequestCopy: function (ownerPtr, linkPtr) {
    var lib = MetaRangeRespawnWebGL;
    if (lib.consumeHandled("copy")) return 0;
    var owner = UTF8ToString(ownerPtr);
    var link = linkPtr ? UTF8ToString(linkPtr) : "";
    lib.doCopy(link, owner);
    return 1;
  },

  MetaRangeRespawnRequestDownloadLink: function (ownerPtr, linkPtr, fileNamePtr) {
    var lib = MetaRangeRespawnWebGL;
    if (lib.consumeHandled("downloadLink")) return 0;
    var owner = UTF8ToString(ownerPtr);
    var link = linkPtr ? UTF8ToString(linkPtr) : "";
    var fileName = fileNamePtr ? UTF8ToString(fileNamePtr) : "";
    lib.doDownloadLink(link, fileName, owner);
    return 1;
  },

  MetaRangeRespawnRequestDownloadQr: function (ownerPtr) {
    var lib = MetaRangeRespawnWebGL;
    if (lib.consumeHandled("downloadQr")) return 0;
    var owner = UTF8ToString(ownerPtr);
    var st = lib.getState();
    lib.doDownloadQr(st.qrBase64, owner);
    return 1;
  }
};

autoAddDeps(Lib_MetaRangeRespawnWebGL, '$MetaRangeRespawnWebGL');
mergeInto(LibraryManager.library, Lib_MetaRangeRespawnWebGL);
