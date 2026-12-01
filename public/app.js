(function () {
  "use strict";

  var GENRES = ["Action", "Comedy", "Drama", "Horror", "Romance", "Thriller", "Sci-Fi"];
  var LANGUAGES = ["English", "Hindi", "Korean", "Japanese", "Spanish", "French"];

  var state = {
    token: localStorage.getItem("cinerec_token") || "",
    theme: localStorage.getItem("cinerec_theme") || "dark",
    user: null,
    meta: { genres: GENRES, languages: LANGUAGES, years: [], decades: [], duplicateTitles: [] },
    currentView: "discover",
    currentLibTab: "watchlist",
    currentAdminTab: "reports",
    homeGenre: "",
    browseGenre: "",
    lastReport: null,
    activeMovieId: null,
    selectedRating: 5,
    lastFocusedEl: null
  };

  function $(id) { return document.getElementById(id); }

  function applyTheme(theme) {
    var normalized = theme === "light" ? "light" : "dark";
    state.theme = normalized;
    localStorage.setItem("cinerec_theme", normalized);
    document.documentElement.setAttribute("data-theme", normalized);
    var icon = $("themeIcon");
    var btn = $("themeToggleBtn");
    if (icon && btn) {
      if (normalized === "light") {
        icon.innerHTML = "&#9790;";
        btn.title = "Switch to Dark Mode";
      } else {
        icon.innerHTML = "&#9728;";
        btn.title = "Switch to White Mode";
      }
    }
  }

  function esc(str) {
    if (str === null || str === undefined) return "";
    return String(str)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;")
      .replace(/'/g, "&#39;");
  }

  function toast(msg, isError) {
    var box = $("toastContainer");
    var el = document.createElement("div");
    el.className = "toast" + (isError ? " error" : "");
    el.textContent = msg;
    box.appendChild(el);
    setTimeout(function () {
      if (el.parentNode) el.parentNode.removeChild(el);
    }, 3200);
  }

  function api(path, opts) {
    opts = opts || {};
    var headers = opts.headers || {};
    if (state.token) {
      headers["Authorization"] = "Bearer " + state.token;
    }
    if (opts.body && typeof opts.body !== "string") {
      headers["Content-Type"] = "application/json";
      opts.body = JSON.stringify(opts.body);
    }
    opts.headers = headers;

    return fetch(path, opts).then(function (res) {
      return res.text().then(function (txt) {
        var data = {};
        try { data = txt ? JSON.parse(txt) : {}; } catch (e) { data = { error: txt }; }
        if (!res.ok) {
          throw new Error(data.error || ("Request failed (" + res.status + ")"));
        }
        return data;
      });
    });
  }

  function posterGradient(accent) {
    var color = accent || "#38bdf8";
    return "linear-gradient(135deg, " + esc(color) + "44, var(--poster-end) 85%)";
  }

  function buildPosterFallback(movie) {
    return (
      '<div class="poster-fallback" aria-hidden="true">' +
        '<span>' + esc(movie.Name) + '</span>' +
        '<span class="muted">' + esc(movie.Genre) + ' &bull; ' + esc(movie.Year) + '</span>' +
      '</div>'
    );
  }

  function makeCardAccessible(el, label, onActivate) {
    el.setAttribute("role", "button");
    el.setAttribute("tabindex", "0");
    el.setAttribute("aria-label", label);
    el.addEventListener("click", onActivate);
    el.addEventListener("keydown", function (e) {
      if (e.key === "Enter" || e.key === " ") {
        e.preventDefault();
        onActivate();
      }
    });
  }

  function similarityPercentFromEntry(entry) {
    if (typeof entry.SimilarityPercent === "number") return Math.max(0, entry.SimilarityPercent);
    if (typeof entry.CosineSimilarity === "number") return Math.max(0, Math.round(entry.CosineSimilarity * 100));
    return null;
  }

  function buildRecDetailHtml(entry) {
    var pct = similarityPercentFromEntry(entry);
    var reasons = entry.Reasons || [];
    var parts = [];
    if (pct !== null || entry.SparseText) {
      parts.push(
        '<div class="similarity-row">' +
          (pct !== null ? '<span class="similarity-pill" title="' + esc(entry.ScoreNote || "Based on TF-IDF text similarity, not predicted enjoyment.") + '">Match: ' + pct + '%</span>' : '') +
          (entry.SparseText ? '<span class="sparse-badge">Limited text</span>' : '') +
        '</div>'
      );
    }
    if (reasons.length) {
      parts.push(
        '<ul class="reason-list">' +
          reasons.slice(0, 3).map(function (r) { return '<li>' + esc(r) + '</li>'; }).join("") +
        '</ul>'
      );
    }
    return parts.join("");
  }

  function renderMovieCard(movie, hintText, extraHtml) {
    var card = document.createElement("div");
    card.className = "movie-card";
    var posterSrc = movie.PosterURL || ("/posters/" + esc(movie.Movie_ID) + ".svg");
    var durText = movie.DurationMinutes ? " &bull; " + esc(movie.DurationMinutes) + "m" : "";
    card.innerHTML =
      '<div class="poster-band" style="background:' + posterGradient(movie.AccentColor) + '">' +
        buildPosterFallback(movie) +
        '<img src="' + esc(posterSrc) + '" alt="' + esc(movie.Name) + ' (' + esc(movie.Year) + ') poster" class="poster-img" loading="lazy" referrerpolicy="no-referrer" data-mid="' + esc(movie.Movie_ID) + '" onerror="if(!this.dataset.fb){this.dataset.fb=1;this.src=\'/posters/\'+this.dataset.mid+\'.svg\';}else{this.style.display=\'none\';}" />' +
        '<span class="genre-tag">' + esc(movie.Genre) + '</span>' +
        '<span class="rating-pill">&#9733; ' + Number(movie.Rating || 0).toFixed(1) + '</span>' +
      '</div>' +
      '<div class="movie-card-body">' +
        '<h3 class="movie-title">' + esc(movie.Name) + '</h3>' +
        '<div class="movie-meta">' + esc(movie.Year) + ' &bull; ' + esc(movie.Language) + durText + '</div>' +
        (hintText ? '<div class="movie-hint">' + esc(hintText) + '</div>' : '') +
        (extraHtml || '') +
      '</div>';

    makeCardAccessible(card, "Open details for " + movie.Name + " (" + movie.Year + ")", function () {
      openMovieModal(movie.Movie_ID);
    });
    return card;
  }

  function renderGridMovies(containerId, items, isRecItem, emptyText, maxCount) {
    var el = $(containerId);
    el.innerHTML = "";
    if (!items || !items.length) {
      el.innerHTML = '<div class="empty-state">' + esc(emptyText || "No movies found.") + '</div>';
      return;
    }
    var list = maxCount && items.length > maxCount ? items.slice(0, maxCount) : items;
    list.forEach(function (entry) {
      var movie = isRecItem ? entry.Movie : entry;
      if (!movie) return;
      var recHtml = isRecItem ? buildRecDetailHtml(entry) : "";
      el.appendChild(renderMovieCard(movie, "", recHtml));
    });
  }

  // ==================== NAVIGATION & AUTH STATE ====================

  function updateAuthUI() {
    var isLogged = !!state.user;
    var isAdmin = isLogged && state.user.Role === "Admin";

    document.querySelectorAll(".auth-only").forEach(function (el) {
      el.classList.toggle("hidden", !isLogged);
    });
    document.querySelectorAll(".admin-only").forEach(function (el) {
      el.classList.toggle("hidden", !isAdmin);
    });
    document.querySelectorAll(".non-admin-only").forEach(function (el) {
      var needsAuth = el.classList.contains("auth-only");
      el.classList.toggle("hidden", isAdmin || state.currentView === "admin" || (needsAuth && !isLogged));
    });

    $("guestActions").classList.toggle("hidden", isLogged);
    $("userActions").classList.toggle("hidden", !isLogged);
    $("heroGuestCta").classList.toggle("hidden", isLogged);

    if (isLogged) {
      var firstName = (state.user.Name || "User").split(" ")[0];
      $("headerUserName").textContent = firstName;
      $("headerUserAvatar").textContent = firstName.charAt(0).toUpperCase();
      $("dropdownUserName").textContent = state.user.Name;
      $("dropdownUserRole").textContent = state.user.Role;
      $("heroTitle").textContent = "Welcome back, " + firstName + ".";
      if (!state.homeGenre && state.user.PreferredGenres && state.user.PreferredGenres.length) {
        state.homeGenre = state.user.PreferredGenres[0];
      }
    } else {
      $("heroTitle").textContent = "Find your next favorite movie.";
      $("personalizedSection").classList.add("hidden");
      $("userDropdown").classList.add("hidden");
      if (["library", "profile", "admin"].indexOf(state.currentView) !== -1) {
        switchView("discover");
      }
    }
  }

  function switchView(viewName) {
    var isAdmin = !!(state.user && state.user.Role === "Admin");
    if (isAdmin && (viewName === "discover" || viewName === "browse" || viewName === "library")) {
      viewName = "admin";
    }
    state.currentView = viewName;
    $("userDropdown").classList.add("hidden");
    document.querySelectorAll(".view").forEach(function (v) {
      v.classList.toggle("active", v.id === "view-" + viewName);
    });
    document.querySelectorAll(".nav-btn").forEach(function (b) {
      b.classList.toggle("active", b.getAttribute("data-view") === viewName);
    });
    document.querySelectorAll(".non-admin-only").forEach(function (el) {
      var needsAuth = el.classList.contains("auth-only");
      el.classList.toggle("hidden", isAdmin || viewName === "admin" || (needsAuth && !state.user));
    });

    if (viewName === "discover") loadDiscover();
    else if (viewName === "browse") runSearch();
    else if (viewName === "library") loadLibraryTab(state.currentLibTab);
    else if (viewName === "profile") loadProfile();
    else if (viewName === "admin") loadAdminTab(state.currentAdminTab);
  }

  function openModal(id) {
    state.lastFocusedEl = document.activeElement;
    var modal = $(id);
    modal.classList.remove("hidden");
    var closeBtn = modal.querySelector(".modal-close");
    if (closeBtn) closeBtn.focus();
  }

  function closeModal(id) {
    var modal = $(id);
    if (modal.classList.contains("hidden")) return;
    modal.classList.add("hidden");
    if (state.lastFocusedEl && typeof state.lastFocusedEl.focus === "function") {
      try { state.lastFocusedEl.focus(); } catch (e) {}
    }
    state.lastFocusedEl = null;
  }

  function closeTopOpenModal() {
    ["adminMovieModal", "authModal", "movieModal"].forEach(function (id) {
      var el = $(id);
      if (el && !el.classList.contains("hidden")) {
        closeModal(id);
      }
    });
  }

  // ==================== HOME / DISCOVER ====================

  function renderHomeGenrePills() {
    var box = $("homeGenrePills");
    box.innerHTML = "";
    var allList = [""].concat(GENRES);
    allList.forEach(function (g) {
      var chip = document.createElement("button");
      chip.type = "button";
      chip.className = "chip" + (state.homeGenre === g ? " selected" : "");
      chip.setAttribute("aria-pressed", state.homeGenre === g ? "true" : "false");
      chip.textContent = g || "All";
      chip.addEventListener("click", function () {
        state.homeGenre = g;
        renderHomeGenrePills();
        loadHomeGenreGrid();
      });
      box.appendChild(chip);
    });
  }

  function loadHomeGenreGrid() {
    var url = "/api/movies?sort=popular" + (state.homeGenre ? "&genre=" + encodeURIComponent(state.homeGenre) : "");
    api(url).then(function (movies) {
      renderGridMovies("genreBrowseGrid", movies, false, "No movies found in this genre.", 8);
    }).catch(function (err) { toast(err.message, true); });
  }

  function loadDiscover() {
    renderHomeGenrePills();
    loadHomeGenreGrid();

    api("/api/movies/popular").then(function (popular) {
      renderGridMovies("popularGrid", popular, false, "No movies available.", 8);
    }).catch(function (err) { toast(err.message, true); });

    if (!state.user) return;

    api("/api/recommendations").then(function (bundle) {
      $("personalizedSection").classList.remove("hidden");
      var fb = (bundle.PipelineTrace && bundle.PipelineTrace.FeedbackSummary) || null;
      if (fb && $("personalizedFeedbackNote")) {
        $("personalizedFeedbackNote").textContent =
          "Personalized using " + fb.Likes + " like(s), " + fb.Dislikes + " dislike(s), " +
          fb.Watchlist + " watchlist item(s), " + fb.Watched + " watched movie(s), and " +
          fb.RecentSearches + " recent search(es). Match % reflects text & metadata similarity, not predicted enjoyment.";
      }
      renderGridMovies("personalizedGrid", bundle.Personalized, true, "Watch, like, or save a movie to get personalized picks.", 8);
      loadNotifications();
    }).catch(function (err) { toast(err.message, true); });
  }

  // ==================== BROWSE & SEARCH ====================

  function loadMetadata() {
    return api("/api/movies/genres").then(function (meta) {
      state.meta = meta;
      fillSelect("searchLanguage", "All Languages", meta.languages || LANGUAGES);
      fillSelect("searchDecade", "All Decades", meta.decades || ["2020s", "2010s", "2000s", "1990s", "Classic (<1990)"]);
      fillSelect("searchYear", "All Years", meta.years || []);
    });
  }

  function fillSelect(id, defaultLabel, values) {
    var sel = $(id);
    if (!sel) return;
    var prev = sel.value;
    sel.innerHTML = '<option value="">' + esc(defaultLabel) + '</option>';
    values.forEach(function (v) {
      var opt = document.createElement("option");
      opt.value = v;
      opt.textContent = v;
      sel.appendChild(opt);
    });
    if (prev) sel.value = prev;
  }

  function renderBrowseGenrePills() {
    var box = $("browseGenrePills");
    box.innerHTML = "";
    [""].concat(GENRES).forEach(function (g) {
      var chip = document.createElement("button");
      chip.type = "button";
      chip.className = "chip" + (state.browseGenre === g ? " selected" : "");
      chip.setAttribute("aria-pressed", state.browseGenre === g ? "true" : "false");
      chip.textContent = g || "All Genres";
      chip.addEventListener("click", function () {
        state.browseGenre = g;
        renderBrowseGenrePills();
        runSearch();
      });
      box.appendChild(chip);
    });
  }

  function resetAllBrowseFilters() {
    $("searchQuery").value = "";
    state.browseGenre = "";
    $("searchLanguage").value = "";
    $("searchDecade").value = "";
    $("searchYear").value = "";
    $("searchDuration").value = "";
    $("searchMinRating").value = "";
    $("searchSort").value = "popular";
    if ($("searchHideWatched")) $("searchHideWatched").checked = false;
    runSearch();
  }

  function runSearch() {
    renderBrowseGenrePills();
    var params = [];
    var q = $("searchQuery").value.trim();
    var g = state.browseGenre;
    var l = $("searchLanguage").value;
    var d = $("searchDecade") ? $("searchDecade").value : "";
    var y = $("searchYear").value;
    var dur = $("searchDuration") ? $("searchDuration").value : "";
    var r = $("searchMinRating").value;
    var s = $("searchSort").value;
    var hw = $("searchHideWatched") && $("searchHideWatched").checked && !!state.user;

    if (q) params.push("q=" + encodeURIComponent(q));
    if (g) params.push("genre=" + encodeURIComponent(g));
    if (l) params.push("language=" + encodeURIComponent(l));
    if (d) params.push("decade=" + encodeURIComponent(d));
    if (y) params.push("year=" + encodeURIComponent(y));
    if (dur) params.push("duration=" + encodeURIComponent(dur));
    if (r) params.push("minRating=" + encodeURIComponent(r));
    if (hw) params.push("hideWatched=true");
    if (s) params.push("sort=" + encodeURIComponent(s));

    var url = "/api/movies" + (params.length ? "?" + params.join("&") : "");
    api(url).then(function (movies) {
      var hasActiveFilter = !!(q || g || l || d || y || dur || r || hw);
      $("searchResultsMeta").textContent = movies.length + " movie" + (movies.length === 1 ? "" : "s") + " found" +
        (!hasActiveFilter ? " (showing full catalog — add a query or filter to narrow down)" : "");
      if (!movies.length) {
        var grid = $("browseGrid");
        grid.innerHTML =
          '<div class="empty-state">' +
            '<p style="margin:0 0 10px;">No movies matched your search or active filters.</p>' +
            '<button class="btn btn-primary btn-sm" id="emptyResetBtn" type="button">Clear all filters</button>' +
          '</div>';
        $("emptyResetBtn").addEventListener("click", resetAllBrowseFilters);
        return;
      }
      renderGridMovies("browseGrid", movies, false, "No movies matched your search.");
    }).catch(function (err) { toast(err.message, true); });
  }

  // ==================== MOVIE DETAILS MODAL ====================

  function openMovieModal(movieId) {
    state.activeMovieId = movieId;
    api("/api/movies/" + encodeURIComponent(movieId)).then(function (data) {
      renderMovieModal(data);
      openModal("movieModal");
    }).catch(function (err) { toast(err.message, true); });
  }

  function renderMovieModal(data) {
    var m = data.movie;
    var reviews = data.reviews || [];
    var similar = data.similar || [];
    var myRev = data.myReview;
    state.selectedRating = myRev ? myRev.Rating : 5;

    var starsHtml = [1, 2, 3, 4, 5].map(function (n) {
      return '<button type="button" class="star-btn ' + (n <= state.selectedRating ? "active" : "") + '" data-star="' + n + '">&#9733;</button>';
    }).join("");

    var userActionsHtml = state.user ? (
      '<div class="detail-actions">' +
        '<button class="btn btn-primary btn-sm" id="btnWatchMovie" type="button">' + (data.watched ? "&#10003; Watched" : "&#9654; Mark Watched") + '</button>' +
        '<button class="btn btn-ghost btn-sm" id="btnToggleWatchlist" type="button">' + (data.inWatchlist ? "&#10003; In Watchlist" : "+ Watchlist") + '</button>' +
        '<button class="btn btn-ghost btn-sm ' + (data.likeValue === 1 ? "btn-primary" : "") + '" id="btnLikeMovie" type="button">&#128077; Like</button>' +
        '<button class="btn btn-ghost btn-sm ' + (data.likeValue === -1 ? "btn-danger" : "") + '" id="btnDislikeMovie" type="button">&#128078; Dislike</button>' +
      '</div>'
    ) : '<p class="muted">Sign in to watch, save to watchlist, rate, or review this movie.</p>';

    var reviewComposerHtml = state.user ? (
      '<form id="reviewForm" class="panel form-stack">' +
        '<h4>' + (myRev ? "Your Rating &amp; Review" : "Rate &amp; Review") + '</h4>' +
        '<div class="star-picker" id="modalStarPicker">' + starsHtml + '</div>' +
        '<textarea id="reviewTextarea" class="input" rows="2" placeholder="Write a review...">' + esc(myRev ? myRev.Review : "") + '</textarea>' +
        (!data.watched ? '<label class="check-row"><input type="checkbox" id="markWatchedChk" checked /><span>Mark as watched</span></label>' : '') +
        '<div class="toolbar-row" style="margin:0;">' +
          '<button type="submit" class="btn btn-primary btn-sm">' + (myRev ? "Update" : "Submit") + '</button>' +
          (myRev ? '<button type="button" class="btn btn-danger btn-sm" id="btnDeleteMyReview">Delete</button>' : '') +
        '</div>' +
      '</form>'
    ) : "";

    var reviewsHtml = reviews.length ? reviews.map(function (r) {
      var isOwn = state.user && state.user.User_ID === r.User_ID;
      return '<div class="review-card">' +
        '<div class="review-head">' +
          '<div><strong>' + esc(r.UserName) + '</strong> <span class="rating-pill">&#9733; ' + esc(r.Rating) + '/5</span></div>' +
          '<div>' +
            (r.Reported ? '<span class="pill pill-warn">Reported</span> ' : '') +
            (state.user && !isOwn && !r.Reported ? '<button class="link-btn btn-report-rev" data-revid="' + esc(r.Review_ID) + '" type="button">Report</button>' : '') +
          '</div>' +
        '</div>' +
        '<p style="margin:4px 0 0;font-size:13px;">' + esc(r.Review || "(Rated)") + '</p>' +
      '</div>';
    }).join("") : '<p class="muted">No reviews yet.</p>';

    var similarHtml = similar.length ? similar.slice(0, 6).map(function (item) {
      var sm = item.Movie;
      var smPoster = sm.PosterURL || ("/posters/" + esc(sm.Movie_ID) + ".svg");
      return '<div class="movie-card similar-pick" data-movieid="' + esc(sm.Movie_ID) + '">' +
        '<div class="poster-band" style="height:150px;background:' + posterGradient(sm.AccentColor) + '">' +
          buildPosterFallback(sm) +
          '<img src="' + esc(smPoster) + '" alt="' + esc(sm.Name) + ' (' + esc(sm.Year) + ') poster" class="poster-img" loading="lazy" referrerpolicy="no-referrer" data-mid="' + esc(sm.Movie_ID) + '" onerror="if(!this.dataset.fb){this.dataset.fb=1;this.src=\'/posters/\'+this.dataset.mid+\'.svg\';}else{this.style.display=\'none\';}" />' +
          '<span class="genre-tag">' + esc(sm.Genre) + '</span>' +
          '<span class="rating-pill">&#9733; ' + Number(sm.Rating).toFixed(1) + '</span>' +
        '</div>' +
        '<div class="movie-card-body">' +
          '<h4 class="movie-title">' + esc(sm.Name) + '</h4>' +
          '<div class="movie-meta">' + esc(sm.Year) + ' &bull; ' + esc(sm.Language) + '</div>' +
          buildRecDetailHtml(item) +
        '</div>' +
      '</div>';
    }).join("") : '<p class="muted">No similar movies found.</p>';

    var dupNotice = (data.duplicateTitleCount && data.duplicateTitleCount > 1)
      ? '<span class="sparse-badge">' + esc(data.duplicateTitleCount) + ' releases share this title &bull; ' + esc(m.Year) + ' edition</span> '
      : '';
    var sparseNotice = (!m.Description && !m.Keywords)
      ? '<div class="muted" style="margin-top:6px;"><em>Limited plot/keyword text available for this title; similarity relies primarily on genre, director, and rating.</em></div>'
      : '';

    var detailPoster = m.PosterURL || ("/posters/" + esc(m.Movie_ID) + ".svg");
    $("movieModalBody").innerHTML =
      '<div class="detail-hero" style="background:' + posterGradient(m.AccentColor) + '">' +
        '<div class="detail-poster-wrap">' +
          buildPosterFallback(m) +
          '<img src="' + esc(detailPoster) + '" alt="' + esc(m.Name) + ' (' + esc(m.Year) + ') poster" class="detail-poster" referrerpolicy="no-referrer" data-mid="' + esc(m.Movie_ID) + '" onerror="if(!this.dataset.fb){this.dataset.fb=1;this.src=\'/posters/\'+this.dataset.mid+\'.svg\';}else{this.style.display=\'none\';}" />' +
        '</div>' +
        '<div class="detail-hero-info">' +
          '<div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">' +
            '<span class="genre-tag">' + esc(m.Genre) + ' &bull; ' + esc(m.Language) + ' &bull; ' + esc(m.Year) + '</span>' +
            '<span class="rating-pill">&#9733; ' + Number(m.Rating).toFixed(1) + ' (' + esc(m.RatingCount) + ')</span>' +
          '</div>' +
          '<h2 style="margin:10px 0 4px;">' + esc(m.Name) + '</h2>' +
          dupNotice +
          '<div class="movie-meta">Directed by <strong>' + esc(m.Director) + '</strong> &bull; ' + esc(m.DurationMinutes || 120) + ' min</div>' +
          '<p style="margin:10px 0 6px;">' + esc(m.Description || "No plot summary available.") + '</p>' +
          '<div class="movie-meta">Cast: ' + esc(m.Cast) + '</div>' +
          sparseNotice +
        '</div>' +
      '</div>' +
      userActionsHtml +
      reviewComposerHtml +
      '<h3 style="margin:14px 0 8px;">Reviews (' + reviews.length + ')</h3>' +
      reviewsHtml +
      '<h3 style="margin:18px 0 4px;">Similar Movies</h3>' +
      '<p class="muted similarity-disclaimer" style="margin-bottom:10px;">Match % reflects TF-IDF plot &amp; metadata similarity, not predicted personal enjoyment.</p>' +
      '<div class="movie-grid">' + similarHtml + '</div>';

    document.querySelectorAll("#modalStarPicker .star-btn").forEach(function (btn) {
      btn.addEventListener("click", function () {
        state.selectedRating = Number(btn.getAttribute("data-star"));
        document.querySelectorAll("#modalStarPicker .star-btn").forEach(function (b) {
          b.classList.toggle("active", Number(b.getAttribute("data-star")) <= state.selectedRating);
        });
      });
    });

    if ($("btnWatchMovie")) {
      $("btnWatchMovie").addEventListener("click", function () {
        api("/api/history", { method: "POST", body: { movieId: m.Movie_ID } }).then(function () {
          toast("Added to watched history!");
          openMovieModal(m.Movie_ID);
          if (state.currentView === "discover") loadDiscover();
        }).catch(function (err) { toast(err.message, true); });
      });
    }

    if ($("btnToggleWatchlist")) {
      $("btnToggleWatchlist").addEventListener("click", function () {
        var req = data.inWatchlist
          ? api("/api/watchlist/" + encodeURIComponent(m.Movie_ID), { method: "DELETE" })
          : api("/api/watchlist", { method: "POST", body: { movieId: m.Movie_ID, status: "Plan to Watch" } });
        req.then(function () {
          toast(data.inWatchlist ? "Removed from watchlist." : "Saved to watchlist!");
          openMovieModal(m.Movie_ID);
          if (state.currentView === "library") loadLibraryTab("watchlist");
        }).catch(function (err) { toast(err.message, true); });
      });
    }

    if ($("btnLikeMovie")) {
      $("btnLikeMovie").addEventListener("click", function () {
        var nextVal = data.likeValue === 1 ? 0 : 1;
        api("/api/movies/" + encodeURIComponent(m.Movie_ID) + "/like", { method: "POST", body: { value: nextVal } }).then(function () {
          toast(nextVal === 1 ? "Liked! Recommendations updated." : "Like removed.");
          openMovieModal(m.Movie_ID);
          if (state.currentView === "discover") loadDiscover();
        }).catch(function (err) { toast(err.message, true); });
      });
    }

    if ($("btnDislikeMovie")) {
      $("btnDislikeMovie").addEventListener("click", function () {
        var nextVal = data.likeValue === -1 ? 0 : -1;
        api("/api/movies/" + encodeURIComponent(m.Movie_ID) + "/like", { method: "POST", body: { value: nextVal } }).then(function () {
          toast(nextVal === -1 ? "Disliked. Hidden from recommendations." : "Dislike removed.");
          openMovieModal(m.Movie_ID);
          if (state.currentView === "discover") loadDiscover();
        }).catch(function (err) { toast(err.message, true); });
      });
    }

    if ($("reviewForm")) {
      $("reviewForm").addEventListener("submit", function (e) {
        e.preventDefault();
        var text = $("reviewTextarea").value.trim();
        var markChk = $("markWatchedChk");
        var markWatched = markChk ? markChk.checked : false;

        var req = myRev
          ? api("/api/reviews/" + encodeURIComponent(myRev.Review_ID), {
              method: "PUT",
              body: { rating: state.selectedRating, review: text }
            })
          : api("/api/movies/" + encodeURIComponent(m.Movie_ID) + "/reviews", {
              method: "POST",
              body: { rating: state.selectedRating, review: text, markWatched: markWatched }
            });

        req.then(function () {
          toast(myRev ? "Review updated!" : "Review saved!");
          openMovieModal(m.Movie_ID);
          if (state.currentView === "discover") loadDiscover();
        }).catch(function (err) { toast(err.message, true); });
      });
    }

    if ($("btnDeleteMyReview") && myRev) {
      $("btnDeleteMyReview").addEventListener("click", function () {
        api("/api/reviews/" + encodeURIComponent(myRev.Review_ID), { method: "DELETE" }).then(function () {
          toast("Review deleted.");
          openMovieModal(m.Movie_ID);
        }).catch(function (err) { toast(err.message, true); });
      });
    }

    document.querySelectorAll(".btn-report-rev").forEach(function (btn) {
      btn.addEventListener("click", function (e) {
        e.stopPropagation();
        var revId = btn.getAttribute("data-revid");
        api("/api/reviews/" + encodeURIComponent(revId) + "/report", {
          method: "POST",
          body: { reason: "Inappropriate content reported by user" }
        }).then(function () {
          toast("Review reported.");
          openMovieModal(m.Movie_ID);
        }).catch(function (err) { toast(err.message, true); });
      });
    });

    document.querySelectorAll(".similar-pick").forEach(function (el) {
      var targetId = el.getAttribute("data-movieid");
      var titleEl = el.querySelector(".movie-title");
      var label = "Open similar movie " + (titleEl ? titleEl.textContent : "");
      makeCardAccessible(el, label, function () {
        openMovieModal(targetId);
      });
    });
  }

  // ==================== MY LIBRARY (Watchlist + History) ====================

  function loadLibraryTab(tab) {
    state.currentLibTab = tab;
    document.querySelectorAll("#librarySubTabs .pill-btn").forEach(function (b) {
      b.classList.toggle("active", b.getAttribute("data-libtab") === tab);
    });
    document.querySelectorAll(".lib-panel").forEach(function (p) {
      p.classList.toggle("hidden", p.id !== "libtab-" + tab);
    });
    if (tab === "watchlist") loadWatchlist();
    else loadHistory();
  }

  function loadWatchlist() {
    api("/api/watchlist").then(function (data) {
      var grid = $("watchlistGrid");
      grid.innerHTML = "";
      if (!data.items || !data.items.length) {
        grid.innerHTML = '<div class="empty-state">Your watchlist is empty. Open any movie and click "+ Watchlist".</div>';
      } else {
        data.items.forEach(function (entry) {
          var extra = '<div style="margin-top:8px;"><button class="btn btn-danger btn-sm btn-rm-wl" data-id="' + esc(entry.movie.Movie_ID) + '" type="button">Remove</button></div>';
          grid.appendChild(renderMovieCard(entry.movie, "", extra));
        });
        grid.querySelectorAll(".btn-rm-wl").forEach(function (btn) {
          btn.addEventListener("click", function (e) {
            e.stopPropagation();
            api("/api/watchlist/" + encodeURIComponent(btn.getAttribute("data-id")), { method: "DELETE" }).then(function () {
              toast("Removed from watchlist.");
              loadWatchlist();
            });
          });
        });
      }
      renderGridMovies("wlSubRecGrid", data.recommendations, true, "Save movies to see watchlist picks.", 4);
    }).catch(function (err) { toast(err.message, true); });
  }

  function loadHistory() {
    api("/api/history").then(function (data) {
      var list = $("historyList");
      list.innerHTML = "";
      if (!data.items || !data.items.length) {
        list.innerHTML = '<div class="empty-state">No watched movies yet.</div>';
      } else {
        data.items.forEach(function (entry) {
          var m = entry.movie;
          var row = document.createElement("div");
          row.className = "history-row";
          row.innerHTML =
            '<div>' +
              '<strong>' + esc(m.Name) + '</strong> <span class="pill">' + esc(m.Genre) + '</span>' +
              '<div class="movie-meta">Watched ' + esc((entry.watchedAt || "").slice(0, 10)) + '</div>' +
            '</div>' +
            '<div class="toolbar-row" style="margin:0;">' +
              '<button class="btn btn-ghost btn-sm btn-open-hist" data-id="' + esc(m.Movie_ID) + '" type="button">Open</button>' +
              '<button class="btn btn-danger btn-sm btn-del-hist" data-id="' + esc(m.Movie_ID) + '" type="button">Remove</button>' +
            '</div>';
          list.appendChild(row);
        });
        list.querySelectorAll(".btn-open-hist").forEach(function (b) {
          b.addEventListener("click", function () { openMovieModal(b.getAttribute("data-id")); });
        });
        list.querySelectorAll(".btn-del-hist").forEach(function (b) {
          b.addEventListener("click", function () {
            api("/api/history/" + encodeURIComponent(b.getAttribute("data-id")), { method: "DELETE" }).then(function () {
              toast("Removed from history.");
              loadHistory();
            });
          });
        });
      }
      renderGridMovies("histSubRecGrid", data.recommendations, true, "Watch movies to see related picks.", 4);
    }).catch(function (err) { toast(err.message, true); });
  }

  // ==================== PROFILE & PREFERENCES ====================

  function renderChipSelector(containerId, options, selected) {
    var box = $(containerId);
    box.innerHTML = "";
    options.forEach(function (opt) {
      var isSelected = selected.indexOf(opt) !== -1;
      var chip = document.createElement("button");
      chip.type = "button";
      chip.className = "chip" + (isSelected ? " selected" : "");
      chip.textContent = opt;
      chip.setAttribute("data-value", opt);
      chip.setAttribute("aria-pressed", isSelected ? "true" : "false");
      chip.addEventListener("click", function () {
        var next = !chip.classList.contains("selected");
        chip.classList.toggle("selected", next);
        chip.setAttribute("aria-pressed", next ? "true" : "false");
      });
      box.appendChild(chip);
    });
  }

  function getSelectedChips(containerId) {
    var out = [];
    $(containerId).querySelectorAll(".chip.selected").forEach(function (c) {
      out.push(c.getAttribute("data-value"));
    });
    return out;
  }

  function loadProfile() {
    api("/api/profile").then(function (u) {
      state.user = u;
      $("profName").value = u.Name || "";
      $("profEmail").value = u.Email || "";
      $("profDob").value = u.DateOfBirth || "";
      renderChipSelector("profGenresGroup", GENRES, u.PreferredGenres || []);
      renderChipSelector("profLanguagesGroup", LANGUAGES, u.PreferredLanguages || []);
      var np = u.NotificationPrefs || { NewMovieAlerts: true, RecommendationAlerts: true };
      $("profNewMovieAlerts").checked = !!np.NewMovieAlerts;
      $("profRecAlerts").checked = !!np.RecommendationAlerts;
    }).catch(function (err) { toast(err.message, true); });
  }

  // ==================== NOTIFICATIONS ====================

  function loadNotifications() {
    if (!state.user) return;
    api("/api/notifications").then(function (data) {
      var badge = $("notifBadge");
      var unread = data.unreadCount || 0;
      badge.textContent = unread;
      badge.classList.toggle("hidden", unread === 0);

      var list = $("notifList");
      list.innerHTML = "";
      if (!data.items || !data.items.length) {
        list.innerHTML = '<div style="padding:16px;" class="muted">No notifications yet.</div>';
        return;
      }
      data.items.forEach(function (n) {
        var row = document.createElement("div");
        row.className = "notif-item" + (n.Read ? "" : " unread");
        row.innerHTML =
          '<div class="notif-item-title">' + esc(n.Title) + '</div>' +
          '<div class="notif-item-msg">' + esc(n.Message) + '</div>' +
          '<div class="notif-item-foot">' +
            '<span>' + esc(n.Type) + '</span>' +
            '<div>' +
              (!n.Read ? '<button class="link-btn btn-nread" data-id="' + esc(n.Notif_ID) + '" type="button">Mark read</button> ' : '') +
              '<button class="link-btn btn-ndel" style="color:var(--danger-text)" data-id="' + esc(n.Notif_ID) + '" type="button">Dismiss</button>' +
            '</div>' +
          '</div>';
        row.addEventListener("click", function () {
          if (!n.Read) {
            api("/api/notifications/" + encodeURIComponent(n.Notif_ID) + "/read", { method: "POST" }).then(loadNotifications);
          }
          if (n.Movie_ID) {
            $("notifDrawer").classList.add("hidden");
            openMovieModal(n.Movie_ID);
          }
        });
        list.appendChild(row);
      });

      list.querySelectorAll(".btn-nread").forEach(function (b) {
        b.addEventListener("click", function (e) {
          e.stopPropagation();
          api("/api/notifications/" + encodeURIComponent(b.getAttribute("data-id")) + "/read", { method: "POST" }).then(loadNotifications);
        });
      });
      list.querySelectorAll(".btn-ndel").forEach(function (b) {
        b.addEventListener("click", function (e) {
          e.stopPropagation();
          api("/api/notifications/" + encodeURIComponent(b.getAttribute("data-id")), { method: "DELETE" }).then(loadNotifications);
        });
      });
    }).catch(function () {});
  }

  // ==================== AUTH MODAL ====================

  function openAuthModal(mode) {
    document.querySelectorAll(".auth-tab").forEach(function (t) {
      t.classList.toggle("active", t.getAttribute("data-authmode") === mode);
    });

    var body = $("authModalBody");
    if (mode === "login" || mode === "admin") {
      var isAdminMode = mode === "admin";
      body.innerHTML =
        '<form id="authForm" class="form-stack">' +
          '<h3>' + (isAdminMode ? "Administrator Sign In" : "Sign In") + '</h3>' +
          '<label class="field"><span>Email</span><input type="email" id="authEmail" class="input" required /></label>' +
          '<label class="field"><span>Password</span><input type="password" id="authPassword" class="input" required /></label>' +
          '<button type="submit" class="btn btn-primary">' + (isAdminMode ? "Sign In as Admin" : "Sign In") + '</button>' +
          '<button type="button" class="link-btn" id="fillDemoBtn">' + (isAdminMode ? "Use demo admin (admin@cinerec.local)" : "Use demo account (swarnava@cinerec.local)") + '</button>' +
        '</form>';

      $("fillDemoBtn").addEventListener("click", function () {
        $("authEmail").value = isAdminMode ? "admin@cinerec.local" : "swarnava@cinerec.local";
        $("authPassword").value = isAdminMode ? "Admin@123" : "User@123";
      });

      $("authForm").addEventListener("submit", function (e) {
        e.preventDefault();
        var endpoint = isAdminMode ? "/api/admin/login" : "/api/auth/login";
        api(endpoint, {
          method: "POST",
          body: { email: $("authEmail").value.trim(), password: $("authPassword").value }
        }).then(function (data) {
          state.token = data.token;
          state.user = data.user;
          localStorage.setItem("cinerec_token", state.token);
          closeModal("authModal");
          updateAuthUI();
          toast("Welcome, " + state.user.Name + "!");
          if (isAdminMode) switchView("admin");
          else loadDiscover();
        }).catch(function (err) { toast(err.message, true); });
      });
    } else if (mode === "register") {
      body.innerHTML =
        '<form id="authForm" class="form-stack">' +
          '<h3>Create Account</h3>' +
          '<label class="field"><span>Full Name</span><input type="text" id="regName" class="input" required /></label>' +
          '<label class="field"><span>Email</span><input type="email" id="regEmail" class="input" required /></label>' +
          '<label class="field"><span>Password (min 6 chars)</span><input type="password" id="regPassword" class="input" minlength="6" required /></label>' +
          '<label class="field"><span>Date of Birth</span><input type="date" id="regDob" class="input" required /></label>' +
          '<div class="field"><span>Favorite Genres</span><div class="chip-group" id="regGenres"></div></div>' +
          '<button type="submit" class="btn btn-primary">Create Account</button>' +
        '</form>';
      renderChipSelector("regGenres", GENRES, ["Action", "Sci-Fi"]);

      $("authForm").addEventListener("submit", function (e) {
        e.preventDefault();
        api("/api/auth/register", {
          method: "POST",
          body: {
            name: $("regName").value.trim(),
            email: $("regEmail").value.trim(),
            password: $("regPassword").value,
            dateOfBirth: $("regDob").value,
            preferredGenres: getSelectedChips("regGenres")
          }
        }).then(function (data) {
          state.token = data.token;
          state.user = data.user;
          localStorage.setItem("cinerec_token", state.token);
          closeModal("authModal");
          updateAuthUI();
          toast("Account created! Welcome, " + state.user.Name);
          loadDiscover();
        }).catch(function (err) { toast(err.message, true); });
      });
    } else if (mode === "reset") {
      body.innerHTML =
        '<form id="authForm" class="form-stack">' +
          '<h3>Reset Password</h3>' +
          '<p class="muted">Enter your email and date of birth to choose a new password.</p>' +
          '<label class="field"><span>Email</span><input type="email" id="rstEmail" class="input" required /></label>' +
          '<label class="field"><span>Date of Birth</span><input type="date" id="rstDob" class="input" required /></label>' +
          '<label class="field"><span>New Password</span><input type="password" id="rstPwd" class="input" minlength="6" required /></label>' +
          '<button type="submit" class="btn btn-primary">Reset Password</button>' +
        '</form>';

      $("authForm").addEventListener("submit", function (e) {
        e.preventDefault();
        api("/api/auth/reset-password", {
          method: "POST",
          body: {
            email: $("rstEmail").value.trim(),
            dateOfBirth: $("rstDob").value,
            newPassword: $("rstPwd").value
          }
        }).then(function (res) {
          toast(res.message || "Password reset.");
          openAuthModal("login");
        }).catch(function (err) { toast(err.message, true); });
      });
    }

    openModal("authModal");
  }

  // ==================== ADMIN CONSOLE ====================

  function loadAdminTab(tab) {
    state.currentAdminTab = tab;
    document.querySelectorAll("#adminSubTabs .pill-btn").forEach(function (b) {
      b.classList.toggle("active", b.getAttribute("data-admintab") === tab);
    });
    document.querySelectorAll(".admin-panel").forEach(function (p) {
      p.classList.toggle("hidden", p.id !== "admintab-" + tab);
    });

    if (tab === "reports") loadAdminReports();
    else if (tab === "movies") loadAdminMovies();
    else if (tab === "users") loadAdminUsers();
    else if (tab === "reviews") loadAdminReviews();
  }

  function loadAdminReports() {
    api("/api/admin/reports").then(function (rep) {
      state.lastReport = rep;
      var us = rep.userSummary || {};
      var ua = rep.userActivity || {};

      $("adminKpiGrid").innerHTML = [
        ["Total Movies", rep.totalMovies],
        ["Registered Users", us.totalRegistered],
        ["Active Users", us.activeUsers],
        ["Total Watches", ua.totalWatches],
        ["Total Reviews", ua.totalReviews],
        ["Reported Reviews", ua.reportedReviews]
      ].map(function (k) {
        return '<div class="kpi-card"><div class="kpi-label">' + esc(k[0]) + '</div><div class="kpi-value">' + esc(k[1]) + '</div></div>';
      }).join("");

      var maxWatch = Math.max(1, (rep.mostWatchedMovies[0] && rep.mostWatchedMovies[0].WatchCount) || 1);
      $("reportMostWatched").innerHTML = rep.mostWatchedMovies.map(function (m) {
        var pct = Math.round((m.WatchCount / maxWatch) * 100);
        return '<div class="bar-row"><div class="bar-label"><span>' + esc(m.Name) + '</span><strong>' + esc(m.WatchCount) + ' watches</strong></div><div class="bar-track"><div class="bar-fill" style="width:' + pct + '%"></div></div></div>';
      }).join("");

      $("reportHighestRated").innerHTML = rep.highestRatedMovies.map(function (m) {
        var pct = Math.round((m.Rating / 5.0) * 100);
        return '<div class="bar-row"><div class="bar-label"><span>' + esc(m.Name) + '</span><strong>&#9733; ' + Number(m.Rating).toFixed(1) + '</strong></div><div class="bar-track"><div class="bar-fill" style="width:' + pct + '%"></div></div></div>';
      }).join("");

      var maxGenreScore = Math.max(1, (rep.popularGenres[0] && rep.popularGenres[0].popularityScore) || 1);
      $("reportPopularGenres").innerHTML = rep.popularGenres.map(function (g) {
        var pct = Math.round((g.popularityScore / maxGenreScore) * 100);
        return '<div class="bar-row"><div class="bar-label"><span>' + esc(g.genre) + '</span><strong>' + esc(g.totalWatches) + ' watches</strong></div><div class="bar-track"><div class="bar-fill" style="width:' + pct + '%"></div></div></div>';
      }).join("");

      $("reportUserActivity").innerHTML = [
        ["Watched Movies", ua.totalWatches],
        ["Reviews Submitted", ua.totalReviews],
        ["Watchlist Items", ua.totalWatchlistItems],
        ["Search Queries", ua.totalSearches],
        ["Likes / Dislikes", ua.totalLikesDislikes],
        ["Notifications", ua.totalNotifications]
      ].map(function (row) {
        return '<div class="bar-label" style="padding:7px 0;border-bottom:1px solid var(--border)"><span>' + esc(row[0]) + '</span><strong>' + esc(row[1]) + '</strong></div>';
      }).join("");
    }).catch(function (err) { toast(err.message, true); });
  }

  function loadAdminMovies() {
    api("/api/movies?sort=name").then(function (movies) {
      var tbody = $("adminMoviesTable").querySelector("tbody");
      tbody.innerHTML = movies.map(function (m) {
        return '<tr>' +
          '<td><code>' + esc(m.Movie_ID) + '</code></td>' +
          '<td><strong>' + esc(m.Name) + '</strong></td>' +
          '<td>' + esc(m.Genre) + '</td>' +
          '<td>' + esc(m.Language) + '</td>' +
          '<td>' + esc(m.Year) + '</td>' +
          '<td>&#9733; ' + Number(m.Rating).toFixed(1) + '</td>' +
          '<td>' + esc(m.WatchCount) + '</td>' +
          '<td>' +
            '<button class="btn btn-ghost btn-sm btn-am-edit" data-id="' + esc(m.Movie_ID) + '" type="button">Edit</button> ' +
            '<button class="btn btn-danger btn-sm btn-am-del" data-id="' + esc(m.Movie_ID) + '" type="button">Delete</button>' +
          '</td>' +
        '</tr>';
      }).join("");

      tbody.querySelectorAll(".btn-am-edit").forEach(function (btn) {
        btn.addEventListener("click", function () {
          var id = btn.getAttribute("data-id");
          var m = movies.find(function (x) { return x.Movie_ID === id; });
          if (!m) return;
          $("adminMovieModalTitle").textContent = "Edit Movie";
          $("amId").value = m.Movie_ID;
          $("amName").value = m.Name;
          $("amGenre").value = m.Genre;
          $("amLanguage").value = m.Language;
          $("amYear").value = m.Year;
          $("amRating").value = m.BaseRating || m.Rating;
          $("amDuration").value = m.DurationMinutes || 120;
          $("amDirector").value = m.Director;
          $("amCast").value = m.Cast;
          $("amDescription").value = m.Description;
          openModal("adminMovieModal");
        });
      });

      tbody.querySelectorAll(".btn-am-del").forEach(function (btn) {
        btn.addEventListener("click", function () {
          var id = btn.getAttribute("data-id");
          if (!confirm("Delete this movie?")) return;
          api("/api/admin/movies/" + encodeURIComponent(id), { method: "DELETE" }).then(function () {
            toast("Movie deleted.");
            loadAdminMovies();
            loadMetadata();
          }).catch(function (err) { toast(err.message, true); });
        });
      });
    }).catch(function (err) { toast(err.message, true); });
  }

  function loadAdminUsers() {
    api("/api/admin/users").then(function (rows) {
      var tbody = $("adminUsersTable").querySelector("tbody");
      tbody.innerHTML = rows.map(function (row) {
        var u = row.user;
        var isSelf = state.user && state.user.User_ID === u.User_ID;
        return '<tr>' +
          '<td><code>' + esc(u.User_ID) + '</code></td>' +
          '<td><strong>' + esc(u.Name) + '</strong><div class="muted">' + esc(u.Email) + '</div></td>' +
          '<td><span class="pill">' + esc(u.Role) + '</span></td>' +
          '<td><span class="pill ' + (u.Active ? "pill-ok" : "pill-warn") + '">' + (u.Active ? "Active" : "Suspended") + '</span></td>' +
          '<td>' + esc((u.PreferredGenres || []).join(", ")) + '</td>' +
          '<td>' + esc(row.watchCount) + ' watched &bull; ' + esc(row.reviewCount) + ' reviews</td>' +
          '<td>' +
            (!isSelf ? '<button class="btn btn-ghost btn-sm btn-au-toggle" data-id="' + esc(u.User_ID) + '" data-active="' + u.Active + '" type="button">' + (u.Active ? "Suspend" : "Activate") + '</button> ' : '<span class="muted">You</span>') +
            (!isSelf ? '<button class="btn btn-danger btn-sm btn-au-del" data-id="' + esc(u.User_ID) + '" type="button">Delete</button>' : '') +
          '</td>' +
        '</tr>';
      }).join("");

      tbody.querySelectorAll(".btn-au-toggle").forEach(function (btn) {
        btn.addEventListener("click", function () {
          var id = btn.getAttribute("data-id");
          var currentlyActive = btn.getAttribute("data-active") === "true";
          api("/api/admin/users/" + encodeURIComponent(id), {
            method: "PUT",
            body: { active: !currentlyActive }
          }).then(function () {
            toast("User updated.");
            loadAdminUsers();
          }).catch(function (err) { toast(err.message, true); });
        });
      });

      tbody.querySelectorAll(".btn-au-del").forEach(function (btn) {
        btn.addEventListener("click", function () {
          var id = btn.getAttribute("data-id");
          if (!confirm("Delete this user account?")) return;
          api("/api/admin/users/" + encodeURIComponent(id), { method: "DELETE" }).then(function () {
            toast("User deleted.");
            loadAdminUsers();
          }).catch(function (err) { toast(err.message, true); });
        });
      });
    }).catch(function (err) { toast(err.message, true); });
  }

  function loadAdminReviews() {
    var reportedOnly = $("filterReportedOnly").checked;
    api("/api/admin/reviews" + (reportedOnly ? "?reported=true" : "")).then(function (revs) {
      var tbody = $("adminReviewsTable").querySelector("tbody");
      tbody.innerHTML = revs.length ? revs.map(function (r) {
        return '<tr>' +
          '<td><strong>' + esc(r.MovieName) + '</strong></td>' +
          '<td>' + esc(r.UserName) + '</td>' +
          '<td>&#9733; ' + esc(r.Rating) + '/5</td>' +
          '<td>' + esc(r.Review) + '</td>' +
          '<td>' + (r.Reported ? '<span class="pill pill-warn">Reported</span>' : '<span class="pill pill-ok">OK</span>') + '</td>' +
          '<td>' +
            (r.Reported ? '<button class="btn btn-ghost btn-sm btn-ar-dismiss" data-id="' + esc(r.Review_ID) + '" type="button">Dismiss</button> ' : '') +
            '<button class="btn btn-danger btn-sm btn-ar-del" data-id="' + esc(r.Review_ID) + '" type="button">Delete</button>' +
          '</td>' +
        '</tr>';
      }).join("") : '<tr><td colspan="6" class="muted">No reviews found.</td></tr>';

      tbody.querySelectorAll(".btn-ar-dismiss").forEach(function (btn) {
        btn.addEventListener("click", function () {
          api("/api/admin/reviews/" + encodeURIComponent(btn.getAttribute("data-id")) + "/dismiss", { method: "POST" }).then(function () {
            toast("Report dismissed.");
            loadAdminReviews();
          });
        });
      });

      tbody.querySelectorAll(".btn-ar-del").forEach(function (btn) {
        btn.addEventListener("click", function () {
          api("/api/admin/reviews/" + encodeURIComponent(btn.getAttribute("data-id")), { method: "DELETE" }).then(function () {
            toast("Review deleted.");
            loadAdminReviews();
          });
        });
      });
    }).catch(function (err) { toast(err.message, true); });
  }

  // ==================== EVENTS & INIT ====================

  function bindEvents() {
    $("themeToggleBtn").addEventListener("click", function () {
      applyTheme(state.theme === "light" ? "dark" : "light");
    });

    $("brandHome").addEventListener("click", function () {
      switchView(state.user && state.user.Role === "Admin" ? "admin" : "discover");
    });
    $("brandHome").addEventListener("keydown", function (e) {
      if (e.key === "Enter" || e.key === " ") {
        e.preventDefault();
        switchView(state.user && state.user.Role === "Admin" ? "admin" : "discover");
      }
    });
    $("browseAllFromHome").addEventListener("click", function () {
      state.browseGenre = "";
      switchView("browse");
    });

    document.querySelectorAll(".nav-btn").forEach(function (btn) {
      btn.addEventListener("click", function () {
        switchView(btn.getAttribute("data-view"));
      });
    });

    document.querySelectorAll("[data-close]").forEach(function (el) {
      el.addEventListener("click", function () {
        closeModal(el.getAttribute("data-close"));
      });
    });

    document.querySelectorAll(".auth-tab").forEach(function (tab) {
      tab.addEventListener("click", function () {
        openAuthModal(tab.getAttribute("data-authmode"));
      });
    });

    $("openLoginBtn").addEventListener("click", function () { openAuthModal("login"); });
    $("openRegisterBtn").addEventListener("click", function () { openAuthModal("register"); });
    $("heroRegisterBtn").addEventListener("click", function () { openAuthModal("register"); });

    $("heroSearchForm").addEventListener("submit", function (e) {
      e.preventDefault();
      var q = $("heroSearchInput").value.trim();
      $("searchQuery").value = q;
      state.browseGenre = "";
      switchView("browse");
      if (!q) {
        toast("Showing full catalog — add keywords or filters to narrow results.");
      }
    });

    $("userMenuBtn").addEventListener("click", function (e) {
      e.stopPropagation();
      var hidden = $("userDropdown").classList.toggle("hidden");
      $("userMenuBtn").setAttribute("aria-expanded", !hidden ? "true" : "false");
      $("notifDrawer").classList.add("hidden");
      $("notifBellBtn").setAttribute("aria-expanded", "false");
    });

    $("goProfileBtn").addEventListener("click", function () {
      switchView("profile");
    });

    $("logoutBtn").addEventListener("click", function () {
      api("/api/auth/logout", { method: "POST" }).catch(function () {}).then(function () {
        state.token = "";
        state.user = null;
        localStorage.removeItem("cinerec_token");
        updateAuthUI();
        toast("Logged out.");
        loadDiscover();
      });
    });

    $("refreshRecsBtn").addEventListener("click", function () {
      api("/api/recommendations/refresh", { method: "POST" }).then(function () {
        toast("Recommendations refreshed!");
        loadDiscover();
      }).catch(function (err) { toast(err.message, true); });
    });

    $("toggleFiltersBtn").addEventListener("click", function () {
      var hidden = $("extraFiltersRow").classList.toggle("hidden");
      $("toggleFiltersBtn").setAttribute("aria-expanded", !hidden ? "true" : "false");
    });

    $("searchForm").addEventListener("submit", function (e) {
      e.preventDefault();
      runSearch();
    });
    ["searchLanguage", "searchDecade", "searchYear", "searchDuration", "searchMinRating", "searchSort", "searchHideWatched"].forEach(function (id) {
      if ($(id)) $(id).addEventListener("change", runSearch);
    });
    $("resetSearchBtn").addEventListener("click", resetAllBrowseFilters);

    document.querySelectorAll("#librarySubTabs .pill-btn").forEach(function (b) {
      b.addEventListener("click", function () {
        loadLibraryTab(b.getAttribute("data-libtab"));
      });
    });

    $("clearAllHistoryBtn").addEventListener("click", function () {
      if (!confirm("Clear your entire watched history?")) return;
      api("/api/history", { method: "DELETE" }).then(function () {
        toast("History cleared.");
        loadHistory();
      });
    });

    $("profileForm").addEventListener("submit", function (e) {
      e.preventDefault();
      api("/api/profile", {
        method: "PUT",
        body: {
          name: $("profName").value.trim(),
          dateOfBirth: $("profDob").value,
          preferredGenres: getSelectedChips("profGenresGroup"),
          preferredLanguages: getSelectedChips("profLanguagesGroup"),
          notificationPrefs: {
            newMovieAlerts: $("profNewMovieAlerts").checked,
            recommendationAlerts: $("profRecAlerts").checked
          }
        }
      }).then(function (u) {
        state.user = u;
        updateAuthUI();
        toast("Profile saved!");
      }).catch(function (err) { toast(err.message, true); });
    });

    $("changePasswordForm").addEventListener("submit", function (e) {
      e.preventDefault();
      var np = $("newPwd").value;
      if (np !== $("confirmNewPwd").value) {
        toast("New passwords do not match.", true);
        return;
      }
      api("/api/auth/change-password", {
        method: "POST",
        body: { currentPassword: $("currPwd").value, newPassword: np }
      }).then(function (res) {
        $("currPwd").value = "";
        $("newPwd").value = "";
        $("confirmNewPwd").value = "";
        toast(res.message || "Password updated.");
      }).catch(function (err) { toast(err.message, true); });
    });

    $("notifBellBtn").addEventListener("click", function (e) {
      e.stopPropagation();
      var hidden = $("notifDrawer").classList.toggle("hidden");
      $("notifBellBtn").setAttribute("aria-expanded", !hidden ? "true" : "false");
      $("userDropdown").classList.add("hidden");
      $("userMenuBtn").setAttribute("aria-expanded", "false");
      loadNotifications();
    });

    document.addEventListener("click", function (e) {
      if (!$("notifDrawer").contains(e.target) && e.target !== $("notifBellBtn") && !$("notifBellBtn").contains(e.target)) {
        $("notifDrawer").classList.add("hidden");
        $("notifBellBtn").setAttribute("aria-expanded", "false");
      }
      if (!$("userDropdown").contains(e.target) && !$("userMenuBtn").contains(e.target)) {
        $("userDropdown").classList.add("hidden");
        $("userMenuBtn").setAttribute("aria-expanded", "false");
      }
    });

    document.addEventListener("keydown", function (e) {
      if (e.key === "Escape") {
        closeTopOpenModal();
        $("notifDrawer").classList.add("hidden");
        $("notifBellBtn").setAttribute("aria-expanded", "false");
        $("userDropdown").classList.add("hidden");
        $("userMenuBtn").setAttribute("aria-expanded", "false");
      }
    });

    $("markAllReadBtn").addEventListener("click", function (e) {
      e.stopPropagation();
      api("/api/notifications/read-all", { method: "POST" }).then(loadNotifications);
    });

    document.querySelectorAll("#adminSubTabs .pill-btn").forEach(function (b) {
      b.addEventListener("click", function () {
        loadAdminTab(b.getAttribute("data-admintab"));
      });
    });

    $("refreshReportsBtn").addEventListener("click", loadAdminReports);
    $("exportReportJsonBtn").addEventListener("click", function () {
      if (!state.lastReport) return;
      var blob = new Blob([JSON.stringify(state.lastReport, null, 2)], { type: "application/json" });
      var a = document.createElement("a");
      a.href = URL.createObjectURL(blob);
      a.download = "cinerec-admin-report.json";
      a.click();
    });

    $("openAddMovieBtn").addEventListener("click", function () {
      $("adminMovieModalTitle").textContent = "Add Movie";
      $("amId").value = "";
      $("adminMovieForm").reset();
      $("amLanguage").value = "English";
      $("amYear").value = "2025";
      $("amRating").value = "4.2";
      $("amDuration").value = "128";
      openModal("adminMovieModal");
    });

    $("adminMovieForm").addEventListener("submit", function (e) {
      e.preventDefault();
      var id = $("amId").value;
      var payload = {
        name: $("amName").value.trim(),
        genre: $("amGenre").value,
        language: $("amLanguage").value.trim(),
        year: Number($("amYear").value),
        rating: Number($("amRating").value),
        durationMinutes: Number($("amDuration").value),
        director: $("amDirector").value.trim(),
        cast: $("amCast").value.trim(),
        description: $("amDescription").value.trim()
      };

      var req = id
        ? api("/api/admin/movies/" + encodeURIComponent(id), { method: "PUT", body: payload })
        : api("/api/admin/movies", { method: "POST", body: payload });

      req.then(function (res) {
        closeModal("adminMovieModal");
        if (id) toast("Movie updated!");
        else toast("Movie added! Notified " + (res.notifiedUsers || 0) + " user(s).");
        loadAdminMovies();
        loadMetadata();
      }).catch(function (err) { toast(err.message, true); });
    });

    $("filterReportedOnly").addEventListener("change", loadAdminReviews);
  }

  function init() {
    applyTheme(state.theme);
    bindEvents();
    loadMetadata().then(function () {
      if (state.token) {
        return api("/api/auth/me").then(function (u) {
          state.user = u;
        }).catch(function () {
          state.token = "";
          localStorage.removeItem("cinerec_token");
        });
      }
    }).then(function () {
      updateAuthUI();
      if (state.user && state.user.Role === "Admin") {
        switchView("admin");
      } else {
        loadDiscover();
      }
    });
  }

  init();
})();
