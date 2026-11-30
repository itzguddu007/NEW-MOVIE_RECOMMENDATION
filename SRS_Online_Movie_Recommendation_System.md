# Software Requirements Specification
## for
## Online Movie Recommendation System (CineRec)

**Version 1.1**  
**Prepared by:** Swarnava Dutta  
**Institution:** Techno Main Salt Lake (CSE - B, Sem 5, Roll: 13000124106)  
**Date:** 29/11/2026  

---

## Table of Contents

- [1. Introduction](#1-introduction)
  - [1.1 Purpose / Objective](#11-purpose--objective)
  - [1.2 Document Conventions (Definitions, Acronyms, Abbreviations)](#12-document-conventions)
  - [1.3 Scope](#13-scope)
  - [1.4 References](#14-references)
- [2. History / Background Study (Sources of Domain Knowledge)](#2-history--background-study)
  - [2.1 Technical Literature](#21-technical-literature)
  - [2.2 Existing Applications](#22-existing-applications)
  - [2.3 Customer / User Survey Instrument](#23-customer--user-survey-instrument)
  - [2.4 Expert Advice & Current / Future Requirements](#24-expert-advice)
- [3. Overall Description & Requirements](#3-overall-description)
  - [3.1 Product Functions, Hardware & Software Requirements](#31-product-functions-hardware--software-requirements)
  - [3.2 Functional Requirements](#32-functional-requirements)
  - [3.3 Non-Functional Requirements](#33-non-functional-requirements)
  - [3.4 User Characteristics](#34-user-characteristics)
  - [3.5 Design & Implementation Constraints](#35-design--implementation-constraints)
  - [3.6 Assumptions & Dependencies](#36-assumptions--dependencies)
- [4. Interface Requirements](#4-interface-requirements)
  - [4.1 User Interfaces](#41-user-interfaces)
  - [4.2 Hardware Interfaces](#42-hardware-interfaces)
  - [4.3 Software Interfaces](#43-software-interfaces)
  - [4.4 Communication Interfaces](#44-communication-interfaces)
- [5. Conclusion](#5-conclusion)

---

## 1. Introduction

### 1.1 Purpose / Objective
The purpose of this Software Requirements Specification (SRS) is to define the functional, non-functional, interface, and architectural requirements of the **Online Movie Recommendation System (CineRec)**. The system provides users with a fast, intuitive web platform for discovering, searching, reviewing, and tracking movies, powered by Natural Language Processing (NLP) and TF-IDF cosine similarity recommendations.

The main objectives of the system are:
- To provide online access to a curated and dataset-driven movie catalog complete with posters, genres, languages, release years, directors, cast, descriptions, and ratings.
- To deliver personalized movie recommendations based on user preferences, viewing history, watchlist items, ratings, likes/dislikes, and search queries.
- To enable fast keyword and semantic movie search using NLP stemming, stopword filtering, and TF-IDF cosine similarity alongside multi-criteria filters (genre, language, release year, minimum rating).
- To allow users to manage personal watchlists, viewing history, ratings, written reviews, and notification preferences through an accessible, responsive interface with both Dark and White (Light) themes.
- To provide administrators with secure tools to manage movies, datasets, user accounts, review moderation, and analytical reports.
- To reduce the time and effort users spend deciding what to watch across large streaming and cinema catalogs.

### 1.2 Document Conventions
This document follows standard IEEE-aligned Software Requirements Specification conventions. Requirements are stated using clear, testable phrasing (`shall`) so that developers, testers, and stakeholders share a consistent understanding of system behaviour.

#### Definitions
- **User:** A registered viewer who accesses personalized recommendations, search, watchlist, viewing history, ratings, and reviews.
- **Guest:** An unauthenticated visitor who can browse popular movies, search the catalog, and view movie details and reviews.
- **Administrator:** An authorized user with elevated privileges responsible for managing the movie catalog, datasets, user accounts, review moderation, and system reports.
- **Movie Record:** A catalog entry containing Movie ID, Title, Genre, Language, Release Year, Director, Cast, Keywords, Description, Poster URL, Rating, and Watch Count.
- **TF-IDF (Term Frequency–Inverse Document Frequency):** A numerical text-representation technique used to weight movie metadata and plot descriptions for similarity computation.
- **Cosine Similarity:** A vector similarity metric measuring the cosine of the angle between two TF-IDF vectors (e.g., two movies, or a user profile vector and a candidate movie).
- **Watchlist:** A personal list of movies a user saves to watch later.
- **Viewing History:** A timestamped record of movies a user has watched.
- **Authentication:** The process of verifying a user's identity via hashed credentials and bearer session tokens before granting access to protected features.
- **Data Store (D1–D5):** Structured persistent storage files maintaining Users (D1), Movies (D2), Ratings & Reviews (D3), Watchlist/History/Searches/Likes (D4), and Recommendations & Notifications (D5).

#### Acronyms and Abbreviations

| Term | Meaning |
| --- | --- |
| SRS | Software Requirements Specification |
| OMRS | Online Movie Recommendation System |
| NLP | Natural Language Processing |
| TF-IDF | Term Frequency–Inverse Document Frequency |
| UI | User Interface |
| API | Application Programming Interface |
| REST | Representational State Transfer |
| CSV | Comma-Separated Values |
| JSON | JavaScript Object Notation |
| DFD | Data Flow Diagram |
| PBKDF2 | Password-Based Key Derivation Function 2 |
| URL | Uniform Resource Locator |

The terms and abbreviations defined above retain these meanings throughout this document.

### 1.3 Scope
The Online Movie Recommendation System (CineRec) provides a web-based platform through which users discover and track movies while administrators manage catalog data and analytics. The system covers the following major areas:

- **User Management & Authentication**
  - New user registration with name, email, password, date of birth, and preferred genres.
  - Secure login, role-based access (User vs. Administrator), password change, date-of-birth-verified password reset, and logout.
  - Profile and notification preference management.
- **Movie Catalog & Dataset Management**
  - Loading and merging structured movie datasets (`datasets/movies_dataset.csv` and `datasets/imdb_top_1000.csv`) with poster artwork (`PosterURL` / `Poster_Link` and local SVG fallbacks).
  - Viewing complete movie details, aggregate ratings, and user reviews.
  - Administrator operations to add, update, and delete movies and reload datasets.
- **NLP Search & Multi-Filter Discovery**
  - Natural-language search using NLP preprocessing (`SnowballStemmer`, stopword removal) and TF-IDF cosine ranking across titles, directors, cast, keywords, and descriptions.
  - Filtering by genre (`Action`, `Comedy`, `Drama`, `Horror`, `Romance`, `Thriller`, `Sci-Fi`), language, release year, and minimum rating, plus sorting options.
- **Recommendation Engine**
  - Personalized recommendations combining user profile preferences, viewing history, watchlist, ratings, likes/dislikes, and search history via a weighted TF-IDF profile vector and cosine similarity.
  - Genre-based, similar-movie (item-to-item TF-IDF cosine similarity), watchlist-based, history-based, and popular/top-rated recommendations.
  - Automatic recommendation updates whenever user preferences, ratings, likes, watchlist, or history change.
- **Rating & Review Management**
  - Rating movies (1–5 stars), writing reviews for watched movies, editing or deleting own reviews, displaying reviews, and reporting inappropriate reviews.
- **Watchlist, Viewing History & Notifications**
  - Adding/removing watchlist items, recording/clearing viewing history, and delivering notifications for matching new movies and updated recommendations.
- **Platform Accessibility**
  - Responsive web application accessible on desktops, laptops, tablets, and smartphones, supporting both Dark and White (Light) display modes.

### 1.4 References
- **Project Specification & DFD Documentation:** *Online Movie Recommendation System* functional requirements (Sections 1–12), DFD Levels 0–3, and Data Dictionary by Swarnava Dutta.
- **Movie Datasets:** Local curated dataset (`datasets/movies_dataset.csv`) and the IMDb Top 1000 dataset (`datasets/imdb_top_1000.csv`).
- **SRS Guidelines:** IEEE Std 830 / ISO/IEC/IEEE 29148 software requirements engineering practices.
- **Technical Frameworks:** FastAPI, Uvicorn, Pandas, NumPy, Scikit-Learn (`TfidfVectorizer`, `cosine_similarity`), and NLTK (`SnowballStemmer`).

---

## 2. History / Background Study
*(Sources of Domain Knowledge)*

The design of the Online Movie Recommendation System draws on established information retrieval techniques, recommendation architectures, streaming platforms, and user-experience best practices.

### 2.1 Technical Literature
Modern movie recommendation platforms combine structured data management with machine-learning-based text and behaviour analysis to solve information overload.

1. **Database & Dataset Management**
   Structured storage is required to maintain consistency across users (D1), movies (D2), ratings/reviews (D3), watchlists/viewing history/searches/likes (D4), and cached recommendations/notifications (D5), while supporting CSV dataset ingestion via Pandas.
2. **Information Retrieval, NLP & TF-IDF Search**
   Literal substring matching often fails when users search by plot themes (e.g., `"dream heist"`). Applying tokenization, stopword removal, `SnowballStemmer` normalization, and bigram TF-IDF vectorization enables fast semantic search over movie titles, keywords, cast, directors, and overviews.
3. **Content-Based & Hybrid Recommendation with Cosine Similarity**
   Representing each movie as a normalized TF-IDF vector allows item-to-item similarity (`cosine_similarity`) for "Similar Movies" as well as user-to-item similarity against a weighted User Profile TF-IDF vector built from viewing history, ratings, likes/dislikes, watchlist, and preferences.
4. **User Authentication & Security**
   Salted PBKDF2 password hashing (`hashlib.pbkdf2_hmac`) and bearer session tokens ensure user accounts, personal libraries, and administrative actions remain protected against unauthorized access.
5. **Responsive Web Design & Accessibility**
   Users discover movies across desktops, tablets, and mobile phones. Responsive CSS grid layouts and selectable White (Light) / Dark themes improve readability across environments.
6. **User-Centred Design**
   Consumer-facing platforms succeed when complex recommendation internals stay behind the scenes, presenting clean cards, poster imagery, simple search/filter controls, and uncluttered navigation (`Home`, `Browse`, `My Library`).

### 2.2 Existing Applications
1. **IMDb**
   Demonstrates comprehensive movie metadata pages (cast, director, synopsis, release year, posters), user star ratings, written reviews, and "More Like This" discovery.
2. **Netflix / Prime Video**
   Demonstrates personalized home rows ("Recommended For You", genre exploration, popular/trending picks), watchlists ("My List"), viewing history tracking, and seamless resume/recommendation loops.
3. **Letterboxd / MovieLens**
   Demonstrates community movie logging, star ratings, personal watchlists, and preference-driven film discovery.

### 2.3 Customer / User Survey Instrument
*(Template section matching the reference SRS model — attach collected Google Form link and response charts once the movie-user survey is conducted.)*

- **Google Form Link:** `[Insert Google Form Link]`
- **Response Sheet Link:** `[Insert Response Sheet Link]`

Recommended survey questions to validate user priorities for the Online Movie Recommendation System:
1. What is your primary user profile? *(Student / Working Professional / Casual Viewer / Film Enthusiast)*
2. How often do you look for movie recommendations online? *(Daily / Weekly / Monthly / Rarely)*
3. Which devices do you primarily use to browse movie platforms? *(Desktop/Laptop / Tablet / Smartphone)*
4. Which features do you find most useful? *(Personalized Picks / Search by Genre & Language / Similar Movies / Watchlist / User Reviews)*
5. Which improvements matter most to you? *(Faster & Smarter Search / Accurate Recommendations / Clean UI & Dark-Light Modes / Better Movie Details & Posters)*
6. How satisfied are you with finding relevant movies quickly on existing platforms (1–5 scale)?

### 2.4 Expert Advice

Based on software engineering best practices and recommendation system design principles, the following guidelines shape the system:

- **Combine metadata with plot NLP:** Weighting genre, director, cast, and keywords alongside stemmed plot descriptions produces much stronger TF-IDF similarity than plot text alone.
- **Keep the consumer UI uncluttered:** Group Watchlist and Watched History under a single `My Library` area, keep filters collapsible, and omit internal algorithm jargon from the consumer interface.
- **Enforce review integrity:** Requiring a movie to be watched (or marked watched) before submitting a written review improves review authenticity, while admin moderation keeps reviews clean.
- **Provide resilient poster loading:** Use dataset poster URLs (`Poster_Link` / `PosterURL`) paired with a local SVG fallback so cards never break visually.

#### Current Requirements
The current system provides:
- User registration, authentication, password change/reset, and logout.
- Admin login, movie CRUD, dataset reloading, user management, review moderation, and analytical reports.
- Dataset-backed movie catalog (117 movies from `movies_dataset.csv` and `imdb_top_1000.csv`) with posters.
- NLP + TF-IDF cosine similarity for personalized, similar-movie, watchlist-based, and history-based recommendations, plus genre-based and popular picks.
- Multi-filter and NLP semantic search.
- Watchlist, viewing history, star ratings, written reviews, likes/dislikes, and notifications.
- Responsive web UI with White (Light) and Dark modes.

#### Future Requirements
Future versions may include:
- Collaborative filtering (matrix factorization / user-user SVD) blended with TF-IDF content similarity.
- Trailer video embeds and streaming-provider availability links.
- Multi-language UI localization and real-time WebSocket notifications.
- Direct Kaggle / CSV upload form inside the Admin Dashboard.

---

## 3. Overall Description

### 3.1 Product Functions, Hardware & Software Requirements

#### Product Functions
The Online Movie Recommendation System provides:
- User registration, login, password management, and profile/genre preference management.
- Browsing and searching movies by title, plot keywords (NLP), genre, language, year, and rating.
- Viewing complete movie details, posters, ratings, and reviews.
- Generating personalized, genre-based, similar-movie, watchlist-based, history-based, and popular recommendations via TF-IDF and cosine similarity.
- Submitting, editing, deleting, and reporting movie ratings and reviews.
- Managing personal watchlists, viewing history, and notification preferences.
- Administrative movie CRUD, user status management, review moderation, and report generation.

#### Hardware Requirements
- **Client-Side Hardware:**
  - Desktop computer, laptop, tablet, or smartphone.
  - Display capable of rendering modern responsive web pages; keyboard/mouse or touch input.
  - Network/internet connection (for external poster images and remote access).
- **Server-Side Hardware:**
  - Host machine capable of running Python 3.12+ and Uvicorn ASGI server.
  - Minimum 2 GB RAM (for Pandas DataFrames, NumPy arrays, and Scikit-Learn TF-IDF matrices) and 500 MB free disk storage for datasets, posters, and JSON data stores.

#### Software Requirements
- **Operating System:** Windows 10/11, Linux, or macOS.
- **Runtime & Backend:** Python 3.12+, FastAPI, Uvicorn, Pydantic.
- **Data & ML/NLP Libraries:** Pandas, NumPy, Scikit-Learn (`TfidfVectorizer`, `cosine_similarity`), NLTK (`SnowballStemmer`).
- **Frontend:** Modern web browser (Chrome, Edge, Firefox, Safari, or Brave) supporting HTML5, CSS3, and ES5/ES6 JavaScript.

---

### 3.2 Functional Requirements

#### 3.2.1 User Management / Authentication
- **3.2.1.1 Customer / User Identification:** The system shall identify users via unique `User_ID` and email credentials, returning validated user/session data or an error message on invalid credentials.
- **3.2.1.2 User Registration:** The system shall allow new users to register by providing Name, Email ID, Password (minimum 6 characters), Date of Birth, and Preferred Genres.
- **3.2.1.3 User Profile & Genre Preferences:** The system shall allow authenticated users to view and update their Name, Date of Birth, Preferred Genres (`Action`, `Comedy`, `Drama`, `Horror`, `Romance`, `Thriller`, `Sci-Fi`), Preferred Languages, and Notification Preferences.
- **3.2.1.4 Login Authentication & Password Management:** The system shall authenticate users with PBKDF2-verified passwords before granting access to personalized features, and allow users to change their password (when authenticated) or reset a forgotten password using Email + Date of Birth verification.
- **3.2.1.5 Logout:** The system shall allow users and administrators to securely terminate their active session by invalidating their bearer token.

#### 3.2.2 Movie Catalog & Dataset Management
- **3.2.2.1 Movie Database & Dataset Ingestion:** The system shall load and maintain movies from CSV datasets (`datasets/movies_dataset.csv` and `datasets/imdb_top_1000.csv`) in persistent storage (`D2_MovieDatabase.json`), storing `Movie_ID`, `Name`, `Genre`, `Language`, `Year`, `Director`, `Cast`, `Keywords`, `Description`, `PosterURL`, `Rating`, `WatchCount`, and `DurationMinutes`.
- **3.2.2.2 View Movie Details:** Users and guests shall be able to view complete details for any movie, including its poster image, cast, director, synopsis, aggregate rating, user reviews, and similar movies.
- **3.2.2.3 Admin Movie CRUD:** Authorized administrators shall be able to add, update, and delete movies, automatically rebuilding the TF-IDF index and notifying matching users on new additions.

#### 3.2.3 Search and Filtering
- **3.2.3.1 NLP & Keyword Search:** The system shall allow users to search movies by title, director, cast, keywords, or natural-language plot phrases using NLP stemming (`SnowballStemmer`) and TF-IDF cosine similarity scoring.
- **3.2.3.2 Multi-Criteria Filtering & Sorting:** Users shall be able to filter movies by Genre, Language, Release Year, and Minimum Rating, and sort results by Popularity, Top Rated, Newest Year, or Title (A–Z). Search queries by authenticated users shall be recorded to refine future recommendations.

#### 3.2.4 Movie Recommendation Engine
- **3.2.4.1 Personalized Recommendations:** The system shall construct a weighted user TF-IDF vector from preferred genres/languages, viewing history, watchlist, ratings, likes/dislikes, and search history, and rank candidate movies using cosine similarity combined with rating and popularity scores.
- **3.2.4.2 Genre-Based Recommendations:** The system shall recommend top movies matching the user's selected or preferred genres.
- **3.2.4.3 Similar Movie Recommendations:** The system shall compute item-to-item TF-IDF cosine similarity for any selected movie to display closely related movies.
- **3.2.4.4 Popular Movie Recommendations:** The system shall display popular and highly rated movies ranked by audience rating and watch count.
- **3.2.4.5 Dynamic Recommendation Updates:** The system shall recalculate and persist user recommendations (`D5_RecommendationDatabase.json`) whenever preferences, ratings, likes/dislikes, watchlist, or viewing history change.

#### 3.2.5 Rating, Review & Feedback Management
- **3.2.5.1 Rate & Review Movie:** Authenticated users shall be able to submit a 1–5 star rating and write a review for movies they have watched (or mark as watched upon submission), automatically updating the movie's aggregate rating.
- **3.2.5.2 Edit & Delete Own Reviews:** Users shall be able to modify or delete their own previously submitted reviews.
- **3.2.5.3 Display & Report Reviews:** The system shall display all reviews for each movie and allow users to report inappropriate reviews for administrator moderation.
- **3.2.5.4 Likes & Dislikes:** Users shall be able to like (`+1`) or dislike (`-1`) movies to directly steer personalized recommendations.

#### 3.2.6 Watchlist, Viewing History & Notifications
- **3.2.6.1 Watchlist Management:** Users shall be able to add movies to their watchlist, view saved movies, remove items, and receive watchlist-based recommendations computed from the TF-IDF centroid of saved items.
- **3.2.6.2 Viewing History Management:** Users shall be able to record watched movies, view their watched history, remove individual entries or clear all history, and receive history-based recommendations.
- **3.2.6.3 Notification Management:** Users shall receive notifications when newly added movies match their preferences or when top recommendations update, and shall be able to toggle notification preferences, mark notifications read, or dismiss them.

#### 3.2.7 Administrator Management & Reporting
- **3.2.7.1 Admin Authentication:** The system shall provide a dedicated admin login check verifying `Role == "Admin"`.
- **3.2.7.2 User & Review Moderation:** Administrators shall be able to view registered users, suspend/activate accounts, delete non-self user accounts, inspect reported reviews, dismiss false reports, or delete inappropriate reviews.
- **3.2.7.3 Report Generation:** Administrators shall be able to generate and export (JSON) analytical reports covering Most Watched Movies, Highest-Rated Movies, Most Popular Genres, Registered User Counts, and User Activity summaries.

---

### 3.3 Non-Functional Requirements

- **3.3.1 Correctness Requirement:** All movie ratings, recommendation cosine scores, watchlist/history states, and administrative counts shall accurately reflect persisted D1–D5 records.
- **3.3.2 Portability Requirement:** As a standards-compliant web application backed by Python FastAPI, the system shall be accessible across desktop, laptop, tablet, and smartphone browsers on Windows, Linux, and macOS.
- **3.3.3 Efficiency Requirement:** Search queries, TF-IDF cosine similarity calculations, and catalog filtering over the loaded dataset shall execute in sub-second response times by keeping the vectorized TF-IDF matrix cached in memory and rebuilding only when catalog data changes.
- **3.3.4 Usability Requirement:** The UI shall provide uncluttered navigation (`Home`, `Browse`, `My Library`), visual poster cards, collapsible advanced filters, instant toast feedback, and a persisted **White (Light) / Dark Mode** toggle.
- **3.3.5 Reusability Requirement:** Modular backend separation (`auth.py`, `datastore.py`, `recommender.py`, `posters.py`, `main.py`) allows the NLP/TF-IDF recommender, authentication service, or dataset loader to be reused independently.
- **3.3.6 Reliability Requirement:** Atomic file writes (`*.tmp` + `os.replace`) with thread-safe locking (`RLock`) shall protect JSON data stores against partial writes during concurrent requests, and external poster images shall fall back automatically to local SVG posters if unreachable.
- **3.3.7 Maintainability Requirement:** Clear REST API routes documented via OpenAPI/Swagger (`/docs`) and automated `pytest` tests (`tests/test_fastapi_app.py`) enable safe updates and feature extensions.

---

### 3.4 User Characteristics

- **Registered Users (Students & Everyday Viewers):** Primary users who want quick, effortless movie discovery without technical complexity; they search by title or mood, browse genres, track watchlists/history, and rate films.
- **Frequent Cinephiles:** Users who actively write reviews, curate genre/language preferences, and rely on nuanced TF-IDF similarity recommendations.
- **Administrators:** Authorized staff who maintain catalog quality, import/reload datasets, moderate reported reviews, manage user accounts, and review engagement reports.
- **Guest Visitors:** Unauthenticated users exploring popular films, searching the catalog, and reading reviews prior to signing up.

---

### 3.5 Design & Implementation Constraints

- **Browser Compatibility:** Frontend HTML/CSS/JS must run cleanly on modern desktop and mobile browsers without requiring client-side build steps.
- **Security & Access Control:** Passwords must never be stored in plaintext; admin endpoints must strictly verify administrator role tokens.
- **Offline Resilience for NLP:** NLP preprocessing (`SnowballStemmer` + built-in `ENGLISH_STOP_WORDS`) must function without requiring external NLTK corpus downloads at runtime.
- **Thread Safety & Concurrency:** Shared in-memory state and JSON persistence must be synchronized under locks for concurrent FastAPI requests.

---

### 3.6 Assumptions & Dependencies

#### Assumptions
- Users have access to an internet-enabled or local-network device with a modern web browser.
- Initial movie datasets (`datasets/movies_dataset.csv` and `datasets/imdb_top_1000.csv`) are present and properly formatted.
- Administrators keep catalog metadata and review moderation up to date.

#### Dependencies
- Python 3.12+ runtime and packages specified in `requirements.txt` (`fastapi`, `uvicorn`, `pandas`, `numpy`, `scikit-learn`, `nltk`, `pydantic`).
- External network access for loading remote `m.media-amazon.com` poster URLs (with automatic fallback to local `/posters/*.svg` assets when offline).
- Browser `localStorage` availability for persisting session tokens and Dark/White theme preference.

---

## 4. Interface Requirements

### 4.1 User Interfaces
The system provides a responsive single-page web interface served from `http://localhost:8080/` containing:
- **Top Navigation Bar:** Brand logo, primary links (`Home`, `Browse`, `My Library`, and `Admin` for admins), **White / Dark Mode** toggle button, notification bell with unread badge and drawer, and account menu / Sign In & Sign Up controls.
- **Home View:** Welcome card with quick search bar, `Recommended For You` grid, interactive `Browse by Genre` pill tabs, and `Popular & Top Rated` grid.
- **Browse View:** Search input, clickable genre filter pills, collapsible `Filters` panel (Language, Year, Minimum Rating, Sort), and responsive movie poster grid.
- **My Library View:** Two clean sub-tabs for **Watchlist** (with watchlist-based recommendations) and **Watched History** (with history-based recommendations and clear history action).
- **Movie Details Modal:** Movie poster, metadata, Watch / Watchlist / Like / Dislike actions, 1–5 star rating picker, review form, review list with report action, and `Similar Movies` poster cards.
- **Profile & Preferences View:** Personal details editor, genre/language preference chips, notification toggles, and password change form.
- **Authentication Modal:** Tabbed dialog for `Sign In`, `Sign Up`, `Admin`, and `Reset Password`.
- **Admin Dashboard:** Tabbed console for `Reports` (KPIs, visual bar charts, JSON export), `Movies` (Add/Edit/Delete modal), `Users` (Suspend/Activate/Delete), and `Reviews` (Reported filter, Dismiss, Delete).

### 4.2 Hardware Interfaces
The application interacts with standard client and server hardware abstractions provided by the host OS and web browser:
- Client display, keyboard, mouse, or touchscreen via the web browser.
- Server network adapter (TCP port `8080`) and filesystem storage for CSV datasets, SVG posters, and D1–D5 JSON files.

### 4.3 Software Interfaces
- **Web Browser:** Renders `public/index.html`, `public/styles.css`, and `public/app.js`.
- **FastAPI & Uvicorn (`backend/main.py`):** Handles HTTP routing, request validation via Pydantic, CORS, static file serving, and OpenAPI docs (`/docs`).
- **Pandas (`backend/datastore.py`):** Parses CSV datasets (`movies_dataset.csv`, `imdb_top_1000.csv`) and synchronizes JSON data stores (`D1`–`D5`).
- **NLTK & Scikit-Learn (`backend/recommender.py`):** Performs `SnowballStemmer` tokenization, `TfidfVectorizer` feature extraction, and `cosine_similarity` scoring.

### 4.4 Communication Interfaces
- **Protocol:** HTTP/1.1 (or HTTPS behind a reverse proxy in production) over TCP port `8080`.
- **Data Format:** `application/json; charset=utf-8` for all `/api/*` endpoints; `text/html`, `text/css`, `application/javascript`, and `image/svg+xml` for frontend assets.
- **Authentication Header:** `Authorization: Bearer <token>` for protected user and administrator endpoints.

---

## 5. Conclusion

The **Online Movie Recommendation System (CineRec)** provides an accessible, responsive, and intelligent platform for movie discovery and management. By combining structured CSV datasets (`movies_dataset.csv` and `imdb_top_1000.csv`), NLP text preprocessing (`SnowballStemmer`), TF-IDF vectorization, and cosine similarity inside a FastAPI backend—paired with a clean, dual-theme (Dark and White) consumer interface—the system satisfies user discovery needs as well as administrative catalog, moderation, and reporting requirements.
