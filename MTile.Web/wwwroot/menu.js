// Menu helpers: saved settings and keyboard navigation (MTile.Web/Pages/Index.Menu.cs).
(function () {
    'use strict';

    window.mtileMenu = {
        get: function (key) { try { return localStorage.getItem(key); } catch (e) { return null; } },
        set: function (key, value) { try { localStorage.setItem(key, String(value)); } catch (e) { } },
        reducedMotion: function () {
            return !!window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
        },
        // Drop ?room= / ?stage= once they are used up, without reloading the page.
        clearLink: function () {
            var u = new URL(window.location.href);
            u.searchParams.delete('room'); u.searchParams.delete('stage');
            history.replaceState(history.state, '', u);
        },
        focus: function (selector) {
            var el = document.querySelector(selector);
            if (el) el.focus();
        }
    };

    function shown(el) { return el.offsetParent !== null && !el.disabled; }

    // Up / Down move between [data-nav] items, Esc presses [data-back]. Enter is the
    // button's own. During play without an overlay the game owns the keyboard.
    window.addEventListener('keydown', function (e) {
        if (window.__mtilePlaying && !window.__mtileModalOpen) return;
        var root = document.querySelector('.mtile-overlay') || document.querySelector('.mtile-lobby');
        if (!root) return;
        if (e.key === 'Escape') {
            var back = root.querySelector('[data-back]');
            if (back && !window.__mtilePlaying) { e.preventDefault(); back.click(); }
            return;
        }
        if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
        var tag = e.target && e.target.tagName;
        if (tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA') return;
        var items = Array.prototype.filter.call(root.querySelectorAll('[data-nav]'), shown);
        if (!items.length) return;
        e.preventDefault();
        var i = items.indexOf(document.activeElement);
        var step = e.key === 'ArrowDown' ? 1 : -1;
        items[i < 0 ? (step > 0 ? 0 : items.length - 1) : (i + step + items.length) % items.length].focus();
    });
})();
