# Database sources and attribution

The MIT license for IPInfo covers the application. Each database has its own
terms. Check those terms for your intended use, automated retrieval and
redistribution before enabling a source.

| Data | Source and terms |
|---|---|
| DB-IP City Lite | [DB-IP City Lite](https://db-ip.com/db/download/ip-to-city-lite), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) |
| DB-IP ASN Lite | [DB-IP ASN Lite](https://db-ip.com/db/download/ip-to-asn-lite), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) |
| ip2region | [Upstream data](https://github.com/lionsoul2014/ip2region/tree/master/data). The [software license](https://github.com/lionsoul2014/ip2region/blob/master/LICENSE.md) covers the software. Separate rights for the full database and automated use require review. |
| QQWry | [Optional distribution](https://github.com/metowolf/qqwry.dat). Rights to the underlying data have not been established. Obtain the necessary rights before use or redistribution. |

Credit [DB-IP](https://db-ip.com/) and link to DB-IP.com on web pages that display
or use its results. Indicate changes where applicable. IPInfo can combine records
and localize names. The API provides attribution and public source links in
`/db-info`.

No IP database files are included in the repository or container image. To
prohibit downloads, set `DatabaseUpdate__Enabled=false` and supply authorized
local files. See [README.md](README.md) for deployment and fixed paths.

The bundled offline place index has separate notices in
[NOTICE.txt](src/Localization/Data/NOTICE.txt), including links and modifications
for Unicode CLDR and Administrative-divisions-of-China. The associated license
texts are in [the data directory](src/Localization/Data/).
