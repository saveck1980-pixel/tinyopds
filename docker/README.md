# TinyOPDS

Lightweight OPDS and web server for a home e-book library: FB2 and EPUB files in folders, ZIP/7z archives
(including PPMd-compressed Flibusta and Librusec packs) and INPX indexes, web reader, search, conversion to
EPUB and MOBI. Cover images in WebP are decoded with libwebp. This image runs TinyOPDS CLI on Mono for NAS
(Synology, QNAP, etc.) and other Linux hosts, amd64 and arm64.

Project, documentation and Windows version: https://github.com/sensboston/tinyopds
Step by step installation for Synology, QNAP, CasaOS and others: https://github.com/sensboston/tinyopds/wiki/Docker_en

## Quick start

`docker-compose.yml` (Synology Container Manager: Project → Create, QNAP Container Station: Applications → Create):

```yaml
services:
  tinyopds:
    image: sensboston/tinyopds:latest
    container_name: tinyopds
    ports:
      - "8080:8080"
    volumes:
      - /volume1/books:/books:ro            # your book library
      - /volume1/docker/tinyopds:/data      # TinyOPDS config, database and log
    environment:
      - PUID=1000                           # user and group the data folder belongs to
      - PGID=1000
      - TZ=Europe/Moscow
      - TINYOPDS_LANGUAGE=ru
    restart: unless-stopped

# Icon and title for CasaOS / ZimaOS (other systems ignore x- fields)
x-casaos:
  main: tinyopds
  title:
    en_us: TinyOPDS
  icon: https://raw.githubusercontent.com/sensboston/tinyopds/master/TinyOPDS/TinyOPDS.png
  port_map: "8080"
```

Or the same with `docker run`:

```
docker run -d --name tinyopds -p 8080:8080 \
  -v /volume1/books:/books:ro -v /volume1/docker/tinyopds:/data \
  -e PUID=1000 -e PGID=1000 -e TZ=Europe/Moscow -e TINYOPDS_LANGUAGE=ru \
  --restart unless-stopped sensboston/tinyopds:latest
```

Then open `http://<NAS address>:8080/` in a browser, and add `http://<NAS address>:8080/opds` as an OPDS catalog
to a reader app (KOReader, Moon+ Reader, FBReader, etc.)

## Folders

| Container folder | What is there |
|---|---|
| `/books` | Book library: FB2, EPUB, ZIP archives, subfolders. Read only access is enough |
| `/data` | `TinyOPDS.config`, database `books.sqlite`, log. Keep it to keep the library between updates |

## Settings

| Variable | Default | Meaning |
|---|---|---|
| `PUID`, `PGID` | 1000 | User and group IDs the files in `/data` belong to (Synology: usually 1026 and 100, see `id` in SSH) |
| `TZ` | UTC | Time zone, e.g. `Europe/Moscow` |
| `TINYOPDS_WATCHLIBRARY` | `true` | Watch the library: copied, renamed and deleted books are processed when copying is over (about 30 seconds) |
| `TINYOPDS_SCAN_INTERVAL_HOURS` | `24` | Rescan the library at this interval, `0` to switch off (for a library on a network share the watcher doesn't see) |
| `TINYOPDS_INPXPATH` | | Path to an `.inpx` file inside the container; imports the collection from the INPX index instead of scanning archives (see below) |
| `TINYOPDS_SEVENZIPPATH` | auto | Path to `7z`/`7zz` if it is not in `PATH` (the image already includes `p7zip-full`) |
| `TINYOPDS_7ZIP_CONCURRENCY` | `4` | Number of parallel external `7z` extractions |
| `TINYOPDS_ANNOTATION_CONCURRENCY` | `4` | Number of parallel INPX annotation extractions for one page |
| `TINYOPDS_ANNOTATION_PREFETCH` | `0` | Prefetch annotations for the next page in background; set `1` to enable (uses more memory) |
| `TINYOPDS_<SETTING>` | | Any setting of `TinyOPDS.config`, name in upper case |

The library is scanned on every start: the first scan indexes all books, the next ones add only new books.

Useful settings: `TINYOPDS_LANGUAGE` (`en`, `ru`, `uk`, `de`, `fr`, `es`, `pl`), `TINYOPDS_SERVERNAME` (library name),
`TINYOPDS_ROOTPREFIX` (OPDS catalog path, `opds` by default), `TINYOPDS_DARKTHEMEONWEB`, `TINYOPDS_ITEMSPEROPDSPAGE`,
`TINYOPDS_FILTERBOOKSBYINTERFACELANGUAGE`, `TINYOPDS_SAVELOGTODISK`. Settings can also be changed in `/data/TinyOPDS.config`
while the container is stopped; environment variables take precedence over the file.

Keep the container port 8080: to use another port, change the left part of `ports`, e.g. `"8090:8080"`.

### INPX collections (Flibusta / Librusec)

TinyOPDS can index a Flibusta/Librusec `.inpx` collection without scanning every archive. Mount the folder with
the `.inpx` file and archives to `/books` and set `TINYOPDS_INPXPATH`, for example:

```yaml
    environment:
      - TINYOPDS_INPXPATH=/books/flibusta_fb2_local_v2.inpx
      - TINYOPDS_LANGUAGE=ru
```

```
/books/
  flibusta_fb2_local_v2.inpx
  fb2.Flibusta.Net/
    f.fb2-173909-177717.zip
    ...
```

- The library root is `/books` (`TINYOPDS_LIBRARYPATH`); archive paths from the INPX are resolved relative to it.
  Archives can be `.zip` (including PPMd) or `.7z` in the root or subfolders.
- Supported INPX formats: legacy 14/15-field and newer 18-field with `structure.info`; `.inp` files are UTF-8 or
  CP1251. Deleted, malformed and unsupported rows are skipped.
- Import is incremental: only new or changed `.inp` files are imported. A test collection of 580,925 books
  (~96 GB of archives) was imported in about 70–85 seconds on a local PC; a repeat check takes about 2 seconds.
  The database is about 750 MB.
- Archives that are not downloaded yet are allowed: metadata is imported, while covers/downloads return 404 until
  the archive appears. Once an archive is copied into `/books` (root or subfolder, `.zip` or `.7z`), covers and
  downloads work without reimporting.
- The INPX index has no annotations. They are read from FB2/EPUB in the archive on first display and cached in
  `/data/books.sqlite`; the first visit to a new page may take a few seconds, repeated visits are instant.
- `p7zip-full` is included in the image for PPMd ZIP and 7z extraction, and libwebp for WebP covers. For very fast
  storage or many CPU cores, raise `TINYOPDS_ANNOTATION_CONCURRENCY` and `TINYOPDS_7ZIP_CONCURRENCY`.
- Reimporting changed `.inp` files keeps cached annotations, `AddedDate` and download history of unchanged books;
  unused authors/series/translators are removed and FTS is rebuilt. The initial import does not mark the whole
  collection as "new books" — only books added by later imports get the current date.

### Password protection

Get the encrypted user list (one or more user/password pairs):

```
docker run --rm sensboston/tinyopds encred user1 password1 user2 password2
```

and set `TINYOPDS_USEHTTPAUTH=true` and `TINYOPDS_CREDENTIALS=<the printed line>`.

Set `TINYOPDS_BANCLIENTS=true` to ban an address for 24 hours after `TINYOPDS_WRONGATTEMPTSCOUNT` (5 by default) wrong
passwords in a row. To see who connects, set `TINYOPDS_SAVELOGTODISK=true` and `TINYOPDS_LOGLEVEL=3`: the log
(`/data/TinyOPDS.log`) then keeps only logins, rejected requests, bans and errors.

### Book uploads

Books (FB2, EPUB, ZIP with one book) can be added from the web interface: double click (double tap) the logo in the page
header. Set `TINYOPDS_ENABLEUPLOADS=true` (size limit `TINYOPDS_MAXUPLOADSIZEMB`, 20 MB by default) and mount the library
without `:ro`: uploaded books are saved to its `Uploads` subfolder. Anyone who opens the web interface can upload,
so use password protection if the server is reachable from the internet.
[Details](https://github.com/sensboston/tinyopds/wiki/Uploads_en).

### File names of downloaded books

A downloaded book is named after its author and title in Latin letters (`Tolkien_J.R.R._The_Hobbit.epub`). Set
`TINYOPDS_ORIGINALFILENAMES=true` to keep the names of the files in the library (`The Hobbit - J.R.R. Tolkien.epub`),
e.g. for KOReader progress sync by file name; books inside archives keep the author and title name.

## Notes

- **First scan.** A large library (hundreds of thousands of books) takes hours on a NAS; the server works while scanning,
  the progress is shown in the container log every 30 seconds. Books copied to the library later appear by themselves,
  no restart is needed. For an INPX collection metadata import is much faster (minutes or seconds instead of hours),
  see the INPX section above; archives are read only when a cover, book or annotation is requested.
- **Database from a PC.** The library can be scanned by TinyOPDS on Windows and `books.sqlite` copied to `/data`,
  if the archives are in the root of the library folder on both computers.
- **Updates.** Pull the new image (Container Manager shows that an update is available) and recreate the container;
  `/data` keeps the library. Some releases ask to rescan the library from scratch, see the release notes.
- **Docker Hub is not reachable?** The image is also published as `ghcr.io/sensboston/tinyopds`.

## Кратко по-русски

OPDS и веб-сервер для домашней библиотеки (FB2, EPUB, ZIP/7z-архивы Флибусты и Либрусека, включая PPMd-ZIP, и индексы INPX). Папку с книгами подключите в `/books`,
папку для настроек и базы — в `/data`, укажите `PUID`/`PGID` пользователя NAS и `TINYOPDS_LANGUAGE=ru`.
Для коллекции INPX задайте `TINYOPDS_INPXPATH=/books/flibusta_fb2_local_v2.inpx`: метаданные импортируются из `.inpx` без сканирования архивов,
аннотации догружаются из FB2/EPUB при первом показе и кешируются; архивы, скопированные позже, подхватываются без повторного импорта.
Заголовки WebP декодируются через libwebp, для 7z/PPMd в образе есть `p7zip-full`.
При переимпорте изменённых `.inp` кеш аннотаций, даты добавления и история скачиваний сохраняются; лишние авторы и серии удаляются.
Первичный импорт не помечает всю коллекцию как новинки.
Веб-интерфейс: `http://<адрес NAS>:8080/`, OPDS-каталог для читалок: `http://<адрес NAS>:8080/opds`.
Если Docker Hub недоступен, тот же образ есть в `ghcr.io/sensboston/tinyopds`.
Подробная инструкция для NAS: https://github.com/sensboston/tinyopds/wiki/Docker_ru
