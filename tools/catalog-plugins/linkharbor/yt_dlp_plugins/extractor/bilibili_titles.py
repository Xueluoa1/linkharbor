"""Keep Bilibili's public card titles when yt-dlp builds a flat playlist."""

from yt_dlp.extractor.bilibili import (
    BilibiliCollectionListIE,
    BilibiliSeriesListIE,
    BilibiliSpaceVideoIE,
)


def _parse_duration(value):
    if isinstance(value, (int, float)) and value > 0:
        return int(value)
    if isinstance(value, str) and ':' in value:
        parts = value.strip().split(':')
        if all(p.isdigit() for p in parts) and 2 <= len(parts) <= 3:
            total = 0
            for p in parts:
                total = total * 60 + int(p)
            return total
    return None


def _with_card_titles(get_entries):
    def entries(page):
        rows = (page.get('list') or {}).get('vlist') or page.get('archives') or []
        by_id = {
            row['bvid']: row
            for row in rows
            if isinstance(row, dict) and row.get('bvid')
        }
        for entry in get_entries(page):
            row = by_id.get(entry.get('id'))
            if row:
                title = row.get('title')
                if isinstance(title, str) and title and not entry.get('title'):
                    entry['title'] = title
                author = row.get('author')
                if isinstance(author, str) and author.strip() and not entry.get('uploader'):
                    entry['uploader'] = author.strip()
                ts = row.get('created') or row.get('pubdate') or row.get('ctime')
                if isinstance(ts, (int, float)) and ts > 0 and not entry.get('timestamp'):
                    entry['timestamp'] = int(ts)
                dur = _parse_duration(row.get('length') or row.get('duration'))
                if dur and not entry.get('duration'):
                    entry['duration'] = dur
            yield entry

    return entries


class SpaceTitlesIE(BilibiliSpaceVideoIE, plugin_name='LinkHarborTitles'):
    def _extract_playlist(self, fetch_page, get_metadata, get_entries):
        return super()._extract_playlist(fetch_page, get_metadata, _with_card_titles(get_entries))


class CollectionTitlesIE(BilibiliCollectionListIE, plugin_name='LinkHarborTitles'):
    def _extract_playlist(self, fetch_page, get_metadata, get_entries):
        return super()._extract_playlist(fetch_page, get_metadata, _with_card_titles(get_entries))


class SeriesTitlesIE(BilibiliSeriesListIE, plugin_name='LinkHarborTitles'):
    def _extract_playlist(self, fetch_page, get_metadata, get_entries):
        return super()._extract_playlist(fetch_page, get_metadata, _with_card_titles(get_entries))
