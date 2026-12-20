// font-loader.js — يحوّل stylesheet الخطوط من media="print" إلى media="all"
// بعد تحميلها. بديل عن onload المضمّن في index.html (يمنعه CSP).
(function() {
    var links = document.querySelectorAll('link[rel="stylesheet"][media="print"]');
    for (var i = 0; i < links.length; i++) {
        links[i].addEventListener('load', function() {
            this.media = 'all';
        });
    }
})();
