"""Keep Bilibili's public card titles when yt-dlp builds a flat playlist."""

from yt_dlp.extractor.bilibili import (
    BilibiliCollectionListIE,
    BilibiliSeriesListIE,
    BilibiliSpaceVideoIE,
)


def _with_card_titles(get_entries):
    def entries(page):
        rows = (page.get('list') or {}).get('vlist') or page.get('archives') or []
        titles = {
            row['bvid']: row['title']
            for row in rows
            if isinstance(row, dict) and row.get('bvid') and isinstance(row.get('title'), str)
        }
        for entry in get_entries(page):
            title = titles.get(entry.get('id'))
            if title and not entry.get('title'):
                entry['title'] = title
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
