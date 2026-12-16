// Small DOM helpers for the quick-match lobby (MTile.Web/Pages/Index.QuickMatch.cs).
// window.mtileQmUi.notifyFound(text): when the tab is hidden, flash the title and play a
// short beep so a player who tabbed away while searching notices the match. No-op when the
// tab is visible.
(function () {
    'use strict';

    var baseTitle = null;
    var flashTimer = null;

    function stopFlash() {
        if (flashTimer !== null) { clearInterval(flashTimer); flashTimer = null; }
        if (baseTitle !== null) { document.title = baseTitle; baseTitle = null; }
    }

    function beep() {
        try {
            var Ctor = window.AudioContext || window.webkitAudioContext;
            if (!Ctor) return;
            var ctx = new Ctor();
            var osc = ctx.createOscillator();
            var gain = ctx.createGain();
            osc.type = 'sine';
            osc.frequency.value = 880;
            gain.gain.setValueAtTime(0.0001, ctx.currentTime);
            gain.gain.exponentialRampToValueAtTime(0.12, ctx.currentTime + 0.02);
            gain.gain.exponentialRampToValueAtTime(0.0001, ctx.currentTime + 0.25);
            osc.connect(gain);
            gain.connect(ctx.destination);
            osc.start();
            osc.stop(ctx.currentTime + 0.3);
            osc.onended = function () { try { ctx.close(); } catch (e) { } };
        } catch (e) { /* audio is best-effort */ }
    }

    document.addEventListener('visibilitychange', function () {
        if (document.visibilityState === 'visible') stopFlash();
    });

    window.mtileQmUi = {
        notifyFound: function (text) {
            if (!document.hidden) return;
            beep();
            stopFlash();
            baseTitle = document.title;
            var msg = String(text || 'Opponent found');
            var on = false;
            flashTimer = setInterval(function () {
                on = !on;
                document.title = on ? msg : baseTitle;
            }, 900);
            document.title = msg;
        },
    };
})();
