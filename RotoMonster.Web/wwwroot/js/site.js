// Please see documentation at https://docs.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

// Write your Javascript code.
$(function () {
    $('[data-toggle="tooltip"]').tooltip()
})
;(function () {
    var src = (document.currentScript && document.currentScript.getAttribute('src')) || '';
    var base = src.split('/js/site.js')[0];
    window.rmSetting = {
        save: function (key, value, allSports) {
            try { document.cookie = key + '=' + encodeURIComponent(value) + '; path=/; max-age=31536000; samesite=lax'; } catch (e) { }
            try {
                return fetch(base + '/api/settings', {
                    method: 'POST',
                    credentials: 'same-origin',
                    keepalive: true,
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ key: key, value: value, allSports: !!allSports })
                }).catch(function () { });
            } catch (e) { return Promise.resolve(); }
        }
    };
})();
