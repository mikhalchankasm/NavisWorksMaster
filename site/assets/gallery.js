/* Scenario clips gallery: opens the clips one after another in a viewer with
   previous/next, autoplay of the next clip, a thumbnail strip, keys and swipe.
   Without this script each card keeps its own native video controls. */
(function () {
  var grid = document.querySelector("#scenarios .clips");
  if (!grid) return;
  var ru = document.documentElement.lang === "ru";
  var t = ru
    ? { all: "Смотреть все подряд", prev: "Предыдущий", next: "Следующий", close: "Закрыть", full: "Во весь экран", auto: "Дальше сам", play: "Смотреть", of: "из" }
    : { all: "Watch all in a row", prev: "Previous", next: "Next", close: "Close", full: "Full screen", auto: "Autoplay next", play: "Watch", of: "of" };

  var clips = [].map.call(grid.querySelectorAll(".clip"), function (card, i) {
    var video = card.querySelector("video");
    var source = video.querySelector("source");
    var text = function (sel) { var el = card.querySelector(sel); return el ? el.textContent : ""; };
    var clip = { src: source ? source.getAttribute("src") : video.getAttribute("src"), poster: video.getAttribute("poster"),
      kicker: text(".clip-kicker"), title: text("h3"), prompt: text(".clip-prompt"), result: text(".clip-result") };
    var media = document.createElement("button");
    media.type = "button";
    media.className = "clip-open";
    media.setAttribute("aria-label", t.play + ": " + clip.title);
    media.innerHTML = '<img alt="" loading="lazy"><span class="clip-play" aria-hidden="true"></span>';
    media.querySelector("img").src = clip.poster;
    media.addEventListener("click", function () { open(i); });
    video.replaceWith(media);
    return clip;
  });

  var start = document.createElement("button");
  start.type = "button";
  start.className = "btn primary clips-all";
  start.textContent = "▶ " + t.all;
  start.addEventListener("click", function () { open(0); });
  grid.parentNode.insertBefore(start, grid);

  var box = document.createElement("div");
  box.className = "viewer";
  box.hidden = true;
  box.setAttribute("role", "dialog");
  box.setAttribute("aria-modal", "true");
  box.innerHTML =
    '<div class="viewer-top"><div class="viewer-title"><span class="clip-kicker"></span><strong></strong><span class="viewer-count"></span></div>' +
    '<label class="viewer-auto"><input type="checkbox" checked> ' + t.auto + "</label>" +
    '<button type="button" class="viewer-btn" data-act="full" title="' + t.full + ' (F)">⛶</button>' +
    '<button type="button" class="viewer-btn" data-act="close" title="' + t.close + ' (Esc)">✕</button></div>' +
    '<div class="viewer-stage"><button type="button" class="viewer-nav" data-act="prev" title="' + t.prev + ' (←)">‹</button>' +
    '<video controls playsinline preload="auto"></video>' +
    '<button type="button" class="viewer-nav" data-act="next" title="' + t.next + ' (→)">›</button></div>' +
    '<p class="viewer-prompt"></p><div class="viewer-strip"></div>';
  document.body.appendChild(box);

  var player = box.querySelector("video");
  var auto = box.querySelector(".viewer-auto input");
  var strip = box.querySelector(".viewer-strip");
  var current = -1;
  var returnFocus = null;
  var nextTimer = null;
  var background = [];

  clips.forEach(function (clip, i) {
    var thumb = document.createElement("button");
    thumb.type = "button";
    thumb.title = clip.title;
    thumb.innerHTML = '<img alt="" loading="lazy"><span></span>';
    thumb.querySelector("img").src = clip.poster;
    thumb.querySelector("span").textContent = clip.kicker;
    thumb.addEventListener("click", function () { show(i); });
    strip.appendChild(thumb);
  });

  function show(i) {
    if (i < 0 || i >= clips.length) return;
    clearTimeout(nextTimer);
    current = i;
    var clip = clips[i];
    box.querySelector(".viewer-title .clip-kicker").textContent = clip.kicker;
    box.querySelector(".viewer-title strong").textContent = clip.title;
    box.querySelector(".viewer-count").textContent = i + 1 + " " + t.of + " " + clips.length;
    box.querySelector(".viewer-prompt").textContent = clip.prompt;
    box.querySelector('[data-act="prev"]').disabled = i === 0;
    box.querySelector('[data-act="next"]').disabled = i === clips.length - 1;
    player.poster = clip.poster;
    player.src = clip.src;
    var playing = player.play();
    if (playing) playing.catch(function () {});
    [].forEach.call(strip.children, function (thumb, n) {
      thumb.classList.toggle("active", n === i);
      if (n === i) thumb.scrollIntoView({ block: "nearest", inline: "center", behavior: "smooth" });
    });
  }

  function open(i) {
    returnFocus = document.activeElement;
    background = [].filter.call(document.body.children, function (el) { return el !== box && !el.inert; });
    background.forEach(function (el) { el.inert = true; });
    box.hidden = false;
    document.documentElement.classList.add("viewer-open");
    show(i);
    box.querySelector('[data-act="close"]').focus();
  }

  function close() {
    clearTimeout(nextTimer);
    background.forEach(function (el) { el.inert = false; });
    background = [];
    if (document.fullscreenElement) document.exitFullscreen().catch(function () {});
    player.pause();
    player.removeAttribute("src");
    player.load();
    box.hidden = true;
    document.documentElement.classList.remove("viewer-open");
    if (returnFocus) returnFocus.focus();
  }

  function fullscreen() {
    if (document.fullscreenElement) document.exitFullscreen().catch(function () {});
    else if (box.requestFullscreen) box.requestFullscreen().catch(function () {});
  }

  box.addEventListener("click", function (e) {
    var act = e.target.closest("[data-act]");
    if (!act) return;
    var a = act.getAttribute("data-act");
    if (a === "prev") show(current - 1);
    else if (a === "next") show(current + 1);
    else if (a === "full") fullscreen();
    else if (a === "close") close();
  });

  player.addEventListener("ended", function () {
    if (auto.checked && current < clips.length - 1) nextTimer = setTimeout(function () { show(current + 1); }, 700);
  });

  document.addEventListener("keydown", function (e) {
    if (box.hidden || e.altKey || e.ctrlKey || e.metaKey) return;
    if (e.key === "ArrowRight") show(current + 1);
    else if (e.key === "ArrowLeft") show(current - 1);
    else if (e.key === "Escape" && !document.fullscreenElement) close();
    else if (e.key === "f" || e.key === "F" || e.key === "а" || e.key === "А") fullscreen();
    else if (e.key === " " && e.target.tagName !== "BUTTON" && e.target.tagName !== "INPUT" && e.target !== player) {
      if (player.paused) player.play(); else player.pause();
    } else return;
    e.preventDefault();
  });

  var touchX = null;
  player.addEventListener("touchstart", function (e) { touchX = e.touches[0].clientX; }, { passive: true });
  player.addEventListener("touchend", function (e) {
    if (touchX === null) return;
    var dx = e.changedTouches[0].clientX - touchX;
    touchX = null;
    if (Math.abs(dx) > 60) show(current + (dx < 0 ? 1 : -1));
  });
})();
