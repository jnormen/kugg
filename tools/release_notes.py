"""Publish one plain-text line per change in the dated Kugg handbook."""
import argparse
from datetime import date
from html import escape
from pathlib import Path
import re


PAGE = Path("docs/handbook/release-notes.html")
NOTES = Path("docs/release-notes.txt")


def promote(page, version, day, notes):
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version):
        raise ValueError("Expected a numeric Kugg version")
    heading = f"<h2>v{version}</h2>"
    if heading in page:
        return page

    intro, opening, history = page.partition("<details open>\n")
    latest = re.match(r'<summary><time datetime="([0-9-]+)">.*?</time> '
                      r'<span>(v[0-9.]+)(?: – (v[0-9.]+))?</span></summary>\n', history)
    if not latest:
        raise ValueError("Cannot identify the latest release day")
    previous = date.fromisoformat(latest[1])
    if day < previous:
        raise ValueError("Release date precedes the latest release")

    items = "\n".join(f"<li>{escape(line.strip())}</li>" for line in notes.splitlines() if line.strip())
    if not items:
        items = "<li>No user-facing changes were listed for this release.</li>"
    entry = f"{heading}\n<ul>{items}</ul>\n"
    if day == previous:
        versions = f"v{version} – {latest[3] or latest[2]}"
        history = history[latest.end():]
    else:
        versions = f"v{version}"
        history = "</details>\n\n<details>\n" + history
    label = f"{day.day} {day:%B %Y}"
    summary = f'<summary><time datetime="{day}">{label}</time> <span>{versions}</span></summary>\n'
    return intro + opening + summary + entry + history


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("version")
    parser.add_argument("day", type=date.fromisoformat)
    args = parser.parse_args()
    page = PAGE.read_text(encoding="utf-8")
    updated = promote(page, args.version, args.day, NOTES.read_text(encoding="utf-8"))
    if updated != page:
        PAGE.write_text(updated, encoding="utf-8")
        NOTES.write_text("", encoding="utf-8")
