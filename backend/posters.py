import html
import os
import textwrap
from typing import Any, Dict


def _genre_motif(genre: str, accent: str) -> str:
    g = (genre or "").lower()
    if g == "sci-fi":
        return (
            f'<circle cx="240" cy="115" r="76" fill="{accent}" fill-opacity="0.18" stroke="{accent}" stroke-opacity="0.5" stroke-width="1.5"/>'
            f'<ellipse cx="240" cy="115" rx="118" ry="26" transform="rotate(-18 240 115)" fill="none" stroke="{accent}" stroke-opacity="0.55" stroke-width="1.5"/>'
            f'<circle cx="72" cy="54" r="2.2" fill="#ffffff" fill-opacity="0.65"/>'
            f'<circle cx="115" cy="92" r="1.5" fill="#ffffff" fill-opacity="0.45"/>'
            f'<circle cx="48" cy="150" r="1.8" fill="#ffffff" fill-opacity="0.5"/>'
        )
    if g == "action":
        return (
            f'<polygon points="150,20 310,0 265,180 110,165" fill="{accent}" fill-opacity="0.18"/>'
            f'<line x1="20" y1="165" x2="290" y2="35" stroke="{accent}" stroke-width="3" stroke-opacity="0.6"/>'
            f'<line x1="60" y1="185" x2="310" y2="65" stroke="#ffffff" stroke-width="1.2" stroke-opacity="0.25"/>'
        )
    if g == "thriller":
        return (
            f'<g fill="{accent}" fill-opacity="0.15">'
            f'<rect x="0" y="25" width="320" height="14"/><rect x="0" y="55" width="320" height="14"/>'
            f'<rect x="0" y="85" width="320" height="14"/><rect x="0" y="115" width="320" height="14"/>'
            f'</g>'
            f'<circle cx="235" cy="96" r="52" fill="none" stroke="{accent}" stroke-opacity="0.65" stroke-width="2.5"/>'
        )
    if g == "horror":
        return (
            f'<circle cx="235" cy="82" r="56" fill="{accent}" fill-opacity="0.22"/>'
            f'<circle cx="255" cy="70" r="46" fill="#0d111a"/>'
            f'<path d="M0 175 Q90 125 180 160 T320 145 L320 220 L0 220 Z" fill="{accent}" fill-opacity="0.18"/>'
        )
    if g == "romance":
        return (
            f'<circle cx="220" cy="92" r="68" fill="{accent}" fill-opacity="0.22"/>'
            f'<circle cx="262" cy="118" r="46" fill="#f472b6" fill-opacity="0.18"/>'
            f'<circle cx="170" cy="70" r="24" fill="#ffffff" fill-opacity="0.1"/>'
        )
    if g == "comedy":
        return (
            f'<polygon points="160,0 70,210 250,210" fill="{accent}" fill-opacity="0.16"/>'
            f'<circle cx="242" cy="78" r="44" fill="{accent}" fill-opacity="0.24"/>'
            f'<circle cx="222" cy="98" r="28" fill="#ffffff" fill-opacity="0.08"/>'
        )
    # Drama / default
    return (
        f'<rect x="26" y="28" width="268" height="150" rx="12" fill="none" stroke="{accent}" stroke-opacity="0.3" stroke-width="1.5"/>'
        f'<circle cx="230" cy="96" r="54" fill="{accent}" fill-opacity="0.18"/>'
    )


def generate_poster_svg(movie: Dict[str, Any]) -> str:
    title = str(movie.get("Name", "Untitled")).strip()
    genre = str(movie.get("Genre", "Drama")).strip()
    year = str(movie.get("Year", "")).strip()
    director = str(movie.get("Director", "")).strip()
    lang = str(movie.get("Language", "")).strip()
    accent = str(movie.get("AccentColor", "#38bdf8")).strip() or "#38bdf8"

    lines = textwrap.wrap(title, width=18)[:3]
    title_tspans = ""
    start_y = 148 if len(lines) <= 2 else 132
    for idx, line in enumerate(lines):
        y = start_y + idx * 28
        title_tspans += f'<text x="22" y="{y}" font-family="Segoe UI, Arial, sans-serif" font-size="22" font-weight="800" fill="#f8fafc">{html.escape(line)}</text>'

    motif = _genre_motif(genre, html.escape(accent))
    return f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 320 220" width="320" height="220">
  <defs>
    <linearGradient id="bg" x1="0" y1="0" x2="1" y2="1">
      <stop offset="0%" stop-color="#0f172a"/>
      <stop offset="55%" stop-color="#111827"/>
      <stop offset="100%" stop-color="{html.escape(accent)}" stop-opacity="0.42"/>
    </linearGradient>
    <linearGradient id="fade" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0%" stop-color="#0b0e14" stop-opacity="0.05"/>
      <stop offset="100%" stop-color="#0b0e14" stop-opacity="0.88"/>
    </linearGradient>
  </defs>
  <rect width="320" height="220" fill="url(#bg)"/>
  {motif}
  <rect width="320" height="220" fill="url(#fade)"/>
  <text x="22" y="34" font-family="Segoe UI, Arial, sans-serif" font-size="11" font-weight="700" letter-spacing="1.5" fill="{html.escape(accent)}">{html.escape(genre.upper())} &#8226; {html.escape(year)}</text>
  {title_tspans}
  <text x="22" y="202" font-family="Segoe UI, Arial, sans-serif" font-size="11" fill="#cbd5e1">Dir. {html.escape(director)} &#8226; {html.escape(lang)}</text>
</svg>'''


def ensure_poster_file(movie: Dict[str, Any], posters_dir: str) -> str:
    os.makedirs(posters_dir, exist_ok=True)
    mid = movie["Movie_ID"]
    filename = f"{mid}.svg"
    full_path = os.path.join(posters_dir, filename)
    if not os.path.exists(full_path):
        with open(full_path, "w", encoding="utf-8") as f:
            f.write(generate_poster_svg(movie))
    return f"/posters/{filename}"
