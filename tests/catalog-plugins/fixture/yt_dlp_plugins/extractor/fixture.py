from yt_dlp.extractor.common import InfoExtractor
from yt_dlp_plugins.extractor.bilibili_titles import SpaceTitlesIE


class _OfflineSpace(SpaceTitlesIE):
    _VALID_URL = r'linkharbor-fixture:(?P<id>\d+)(?P<video>/video)'

    def _extract_playlist(self, fetch_page, get_metadata, get_entries):
        # Run the bundled extractor's real pagination and entry builder on two offline pages.
        cards = [
            {'bvid': 'BV1cHk6zzEXA', 'title': '第一条 · 星叙'},
            {'bvid': 'BV19ayzzfE7r'},
            {'bvid': 'BV1akynzgEbt', 'title': '第三条 · 教程'},
        ]

        def fixture_page(index):
            return {'page': {'count': len(cards), 'ps': 2},
                    'list': {'vlist': cards[index * 2:index * 2 + 2]}}

        return super()._extract_playlist(fixture_page, get_metadata, get_entries)


class LinkHarborSpaceFixtureIE(InfoExtractor):
    _VALID_URL = _OfflineSpace._VALID_URL

    def _real_extract(self, url):
        return _OfflineSpace(self._downloader)._real_extract(url)
