// Clipboard bridge for WebGL builds.
//
// Unity's GUIUtility.systemCopyBuffer is write-only on WebGL: reading it returns whatever Unity
// last wrote, which for a fresh page is an empty string. So "Paste from clipboard" on the handoff
// screen silently did nothing in a browser build while working fine in the editor.
//
// Two ways in, because the browser offers no single reliable one:
//
//   1. The "paste" event. Fires on Ctrl+V and carries the text with it, needing no permission at
//      all because the user's keystroke is the consent. This is the dependable path.
//   2. navigator.clipboard.readText(). What the on-screen button needs, since there is no paste
//      event behind a click — but it is permission-gated and rejects outright on some browsers.
//
// Both drop their text into the same slot, which C# drains on its next frame. Nothing here throws
// into the game: every path is wrapped, and failure just leaves the slot empty.

mergeInto(LibraryManager.library, {

  PlayProbeClipboardInit: function () {
    if (window.__playProbeClipboard) {
      return;
    }

    window.__playProbeClipboard = { text: "", denied: false };

    document.addEventListener("paste", function (event) {
      try {
        var data = event.clipboardData || window.clipboardData;
        if (!data) {
          return;
        }

        var text = data.getData("text");
        if (text) {
          window.__playProbeClipboard.text = text;
        }
      } catch (error) {
        /* A paste we cannot read is the same as no paste. */
      }
    });
  },

  PlayProbeClipboardRequestRead: function () {
    var slot = window.__playProbeClipboard;
    if (!slot) {
      return;
    }

    slot.denied = false;

    try {
      if (!navigator.clipboard || !navigator.clipboard.readText) {
        slot.denied = true;
        return;
      }

      navigator.clipboard.readText().then(function (text) {
        if (text) {
          slot.text = text;
        }
      }).catch(function () {
        // Permission refused, or no transient activation. The Ctrl+V path still works, and C#
        // reads this flag to say so instead of leaving the tester staring at a dead button.
        slot.denied = true;
      });
    } catch (error) {
      slot.denied = true;
    }
  },

  // Returns the pending text and clears it, so each paste is consumed exactly once.
  PlayProbeClipboardTake: function () {
    var slot = window.__playProbeClipboard;
    var text = (slot && slot.text) || "";

    if (slot) {
      slot.text = "";
    }

    var size = lengthBytesUTF8(text) + 1;
    var buffer = _malloc(size);
    stringToUTF8(text, buffer, size);
    return buffer;
  },

  PlayProbeClipboardWasDenied: function () {
    var slot = window.__playProbeClipboard;
    return slot && slot.denied ? 1 : 0;
  },

  PlayProbeClipboardFree: function (buffer) {
    _free(buffer);
  },
});
