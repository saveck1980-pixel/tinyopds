# TinyOPDS 3.24
Lightweight and powerful OPDS server for home libraries

![](https://github.com/sensboston/tinyopds/blob/master/wiki/ss1.png?raw=true)

TinyOPDS is a simple and lightweight OPDS server written in C#. Works on Windows, Linux and macOS via .NET or Mono.

## What's new in 3.24

- **File names of downloaded books**: books can be downloaded with the names of their files in the library (`The Hobbit - J.R.R. Tolkien.epub`) instead of the author and title in Latin letters (`Tolkien_J.R.R._The_Hobbit.epub`). Off by default: set `OriginalFileNames` in the config file, or `TINYOPDS_ORIGINALFILENAMES=true` in Docker. Useful when a reader matches books by file name, e.g. KOReader progress sync

## Fork additions: 7z/PPMd, WebP and INPX collections

This fork of TinyOPDS adds support for large Flibusta/Librusec collections and additional formats:

- **7z and PPMd ZIP archives** — FB2/EPUB books and covers can be stored in `.7z` archives and in ZIP archives compressed with PPMd/BZip2/LZMA/Deflate64 (Flibusta FB2 packs use PPMd). Reading uses the external `7z` CLI when available (faster, supports all formats) and falls back to SharpCompress. The Docker image includes `p7zip-full`. On Windows put `7z.exe`/`7za.exe`/`7zz.exe` next to `TinyOPDS.exe`, install 7-Zip, or set `TINYOPDS_SEVENZIPPATH`; the lookup also checks `PATH` and `C:\Program Files\7-Zip`. Parallel extraction defaults to 4 jobs (`TINYOPDS_7ZIP_CONCURRENCY`).
- **WebP covers** — WebP cover images are decoded with libwebp (bundled `libwebpdecoder-3.dll` for Windows x86/x64, `libwebp7` in Docker); the image format is detected by content, not only by file extension.
- **Fast INPX library import** — set `InpxPath` in `TinyOPDS.config` (or `TINYOPDS_INPXPATH` in Docker/environment) to an `.inpx` file to index a collection from its `.inp` metadata without opening book archives. Both the legacy 14/15-field format and the newer 18-field format with numbered `structure.info` are supported; `.inp` files are decoded as UTF-8 with CP1251 fallback; deleted, malformed and unsupported rows are skipped; Flibusta genre tags unknown to the old taxonomy are mapped to canonical genres (e.g. `popadancy` → `Попаданцы`) or registered automatically instead of being dropped. Each `.inp` is fingerprinted, so rescans import only new or changed files. The first import drops/restores indexes and triggers and rebuilds the FTS index in bulk. On a test collection of 580,925 books (~96 GB of PPMd archives), metadata import took about 70–85 seconds on a local PC (a repeat run about 2 seconds), database size ~750 MB, RSS ~365 MB. The library root is `LibraryPath`; if it is empty, the folder containing the `.inpx` file is used. Archives may be in the library root or in subfolders (`.zip` or `.7z`), and their paths are resolved relative to the library root.
- **Lazy annotations** — the INPX index contains no annotations. They are read from the FB2/EPUB inside the archive on first display and cached in SQLite (`Books.AnnotationResolved`). The first visit to a page can take a few seconds while annotations are extracted; repeated visits are instant. Existing databases are migrated automatically. Covers/downloads for books whose archive has not been downloaded yet return 404 and placeholder covers are not cached; once the archive appears in the library folder (root or subfolder, `.zip` or `.7z`), covers and downloads work without reimporting.
- **OPDS and reader fixes** — book entries include `<summary>` as well as `<content>`, with a fallback to the body annotation when an FB2 has no `<annotation>`; EPUB cover file names are normalized and duplicate cover ZIP entries are handled; missing category icons fall back to existing icons; the web reader recognizes formats by content (MIME sniffing); EPUB/MOBI conversion has been improved; the author → series view lists FB2 books for all OPDS clients (offering EPUB conversion when FB2 is not advertised), authors with series always open the series/author page, and series names containing `/` or `+` open correctly; a book can belong to several series (author and publisher sequences from FB2, and multiple series rows in INPX), all of its series are shown in OPDS entries, and colons inside series names (e.g. `Коты-Воители: Воители`) are preserved.

- **Safe INPX reimports and cleanup** — when an `.inp` file changes (or the importer format evolves), cached annotations, `AddedDate` and download history of unchanged books are preserved across the reimport. A fresh INPX import does not mark the whole collection as new books; only books added by later imports get the current date. Unused authors, series and translators are removed and the FTS index is rebuilt, keeping the database compact. Orphan cleanup also runs when the catalog is already up to date.

- **OPDS performance** — series and author catalogs paginate and sort in SQL (relations are loaded only for the visible page), author → series counts are grouped in SQL, `author-sequence` has pagination, and the OPDS search page size is respected instead of loading 1000 entries. Annotation extraction is deduplicated across concurrent requests; background prefetch of the next page is off by default (set `TINYOPDS_ANNOTATION_PREFETCH=1` to enable it, memory use will be higher).

Example INPX layout:

```
/books/
  flibusta_fb2_local_v2.inpx
  fb2.Flibusta.Net/
    f.fb2-173909-177717.zip
    ...
```

Set `InpxPath=/books/flibusta_fb2_local_v2.inpx` (and `LibraryPath=/books` if your build does not default it to the INPX folder). No annotations are stored in the INPX file itself; they are loaded on demand from the archives as described above.

## What's new in 3.23

- **The web reader remembers where you stopped** in every book and opens it there. The place is kept as the paragraph at the top of the screen, so it survives a change of the font, margins, window size or a page translation. It is kept by the browser: a phone and a computer remember each its own
- **Notes**: note marks are written as in the book ("[3]" stays "[3]"), the note window stands out from the page in every theme, the phone note has a handle as Android sheets do
- **Site icon on phones**: the icon of TinyOPDS is shown in mobile browsers and on the home screen (it was behind the login and too small for them)

## What's new in 3.22

- **Notes in the web reader**: note marks are shown raised above the line, a click shows the note in a popup at the mark; on a phone the note appears at the bottom for a few seconds, a tap on a long note opens it whole and **Back to text** returns. The notes are also shown after the text, as in a printed book. FB2 and EPUB
- **Covers of a new version of a book**: a book deleted and uploaded again (a translation in progress) shows its new cover in the browser and in reader apps; covers are kept by the browser, so lists of books open faster
- The web reader shows superscripts and subscripts (H₂O, x²); EPUB books with horizontal rules open again
- Fixes published as updates of 3.21: a book of several authors shows its first author (not the first in the alphabet); requests coming through a tunnel (Cloudflare) no longer count as failed logins and don't lead to a ban

The first visit downloads all covers once more: their addresses have changed.

## What's new in 3.21

- **Search finds titles and names with "ё"** when you type "е" and vice versa ("желтые короли" finds "Жёлтые короли")
- **Browsing authors is instant**: the first letters and author lists come from memory, without the pause after the program was idle; authors of new books appear right after a scan
- **Password protection**: reader apps stay logged in after a restart or an update (FBReader kept losing its search), phones with changing IPv6 addresses stay recognized; only wrong passwords count as failed logins and lead to a ban, which now lasts 24 hours and survives restarts
- **New log level "Logins and errors"** keeps the log small enough to leave it on; the log is rotated at 10 MB

The first start rebuilds the search index (a few seconds to a minute on a big library).

## What's new in 3.20

- **Book uploads from the web interface** - add FB2, EPUB or a zipped book from a phone or another computer: double click (double tap) the logo in the page header. Uploaded books go to the `Uploads` subfolder of the library, appear in the **Uploaded books** catalog and can be deleted from the web interface. Off by default, see [Book uploads](https://github.com/sensboston/tinyopds/wiki/Uploads_en)
- **Automatic updates** (Windows, optional) - a new release is downloaded, checked by its SHA-256 digest and installed with a restart; the update check also finds patch releases and repeats a missed notification daily
- **Series** - a book is listed in all its series, and variants of one series name (case, ё/е, blanks, a trailing dot) are merged; an existing database is fixed on the first start, a rescan adds the missing second series of books
- **EPUB covers** with blanks or other encoded characters in the image file name are shown
- **Program window** keeps its size and position after display changes (TV standby, remote desktop), a click on the tray icon brings it to the front

Upgrading from 3.18 doesn't require a rescan.

## TinyOPDS 3.18 - Revolutionary Update!

After installing this release (3.18), I strongly recommend deleting the database file (books.sqlite) and rescanning the library from scratch.

**TinyOPDS 3.18** - the result of intensive development with **over 85% of code rewritten**. The main change is the transition from in-memory storage to using a **standard SQL engine**, paving the way for porting to any server platform.

### Key changes in version 3.18:

- **SQLite database** - instead of loading the entire library into memory, now uses a standard SQL engine with FTS5 full-text search
- **Modern web interface** - fully functional embedded website with beautiful design, responsive layout, and pagination support for large collections
- **Universal web reader** - unique built-in reader for FB2 and EPUB files accessible through any browser, with functionality comparable to specialized reader apps (themes, font settings, bookmarks)
- **Revolutionary search** - unique combination of Russian Soundex and intelligent transliteration allows finding "Dostoevsky" by searching "Достоевский" and vice versa, plus typo correction
- **Dramatic memory reduction** - from 1.6GB to 120-150MB for a 500,000 book library (but for smaller libraries (80000 books), app runs even on Raspberry Pi Zero 2 W with 1GB RAM!)
- **Smart scanning** - automatic duplicate detection and removal, keeping the best versions
- **Redesigned HTTP server** - now efficiently handles parallel requests from multiple clients
- **TinyOPDSCLI** - console version renamed and modernized to current standards
- **Easy installation** - CLI now has installer option for Linux and macOS, no command line knowledge required
- **Multi-language support** - interface (GUI and embedded website) localized in 7 languages

### Real performance metrics:

| Metric | Version 2.x | Version 3.x |
|--------|------------|------------|
| Architecture | All in memory | SQL engine |
| RAM for 500K books | ~1.6 GB | ~120-150 MB |
| Web interface | Basic | Modern with pagination |
| Book reader | No | FB2 + EPUB |
| Parallel requests | Limited | Up to 100 clients |
| Typo-tolerant search | No | Yes |
| Transliteration | No | Yes |
| Duplicates | Stored | Auto-removed |
| Installers | Windows | Windows, Linux, macOS, Docker |

### System Requirements

- **.NET Framework 4.8** (Windows) or **Mono 6.0+** (Linux/macOS)
- **2+ GB RAM** minimum (for large libraries 500000+ books)
- **10 MB** for application + **2GB** for the large library database

### Docker for NAS (beta)

TinyOPDS CLI is available as a Docker image [sensboston/tinyopds](https://hub.docker.com/r/sensboston/tinyopds) (amd64 and arm64, also `ghcr.io/sensboston/tinyopds`) for Synology, QNAP, CasaOS and other NAS. The library is scanned on start, new books copied to the library folder appear by themselves.

```yaml
services:
  tinyopds:
    image: sensboston/tinyopds:latest
    ports:
      - "8080:8080"
    volumes:
      - /volume1/books:/books:ro
      - /volume1/docker/tinyopds:/data
    environment:
      - PUID=1026
      - PGID=100
      - TINYOPDS_LANGUAGE=en
    restart: unless-stopped
```

Web interface: `http://<NAS address>:8080/`, OPDS catalog: `http://<NAS address>:8080/opds`. Step by step installation for different NAS: [Docker (NAS)](https://github.com/sensboston/tinyopds/wiki/Docker_en).

> The image was not tested on real NAS hardware yet (automated tests on Linux amd64/arm64 and the CasaOS demo only). If you run it on a NAS, please report your NAS model and results in [issues](https://github.com/sensboston/tinyopds/issues).

### Documentation

For detailed documentation, installation and configuration instructions, please visit the [Project Wiki](https://github.com/sensboston/tinyopds/wiki)

### Support Development

If TinyOPDS helped organize your library, you can support development - donation links are available on the right side of this page.

---

## TinyOPDS 3.24
Легкий та потужний OPDS сервер для домашніх бібліотек

TinyOPDS - це простий та легкий OPDS сервер, написаний на C#. Працює на Windows, Linux та macOS через .NET або Mono.

## Що нового у 3.24

- **Імена файлів скачаних книг**: книги можна скачувати з іменами їхніх файлів у бібліотеці (`Шевченко - Кобзар.epub`) замість автора і назви латиницею (`Shevchenko_Taras_Kobzar.epub`). Типово вимкнено: параметр `OriginalFileNames` у файлі налаштувань або `TINYOPDS_ORIGINALFILENAMES=true` у Docker. Корисно, якщо читалка зіставляє книги за іменем файлу, наприклад синхронізація прогресу KOReader

## Доповнення цього форку: 7z/PPMd, WebP та колекції INPX

Цей форк TinyOPDS додає підтримку великих колекцій Flibusta/Librusec і додаткових форматів:

- **Архіви 7z і ZIP з PPMd** — FB2/EPUB та обкладинки можуть зберігатися в `.7z` і в ZIP-архівах з PPMd/BZip2/LZMA/Deflate64 (пакети Flibusta FB2 використовують PPMd). Читання йде через зовнішній `7z` CLI, коли він доступний (швидше, підтримує всі формати), з відкатом на SharpCompress. Docker-образ містить `p7zip-full`. На Windows покладіть `7z.exe`/`7za.exe`/`7zz.exe` поруч із `TinyOPDS.exe`, встановіть 7-Zip або задайте `TINYOPDS_SEVENZIPPATH`; пошук також перевіряє `PATH` і `C:\Program Files\7-Zip`. Паралельне вилучення типово працює у 4 потоки (`TINYOPDS_7ZIP_CONCURRENCY`).
- **Обкладинки WebP** — зображення WebP декодуються через libwebp (вбудовані `libwebpdecoder-3.dll` для Windows x86/x64, `libwebp7` у Docker); формат визначається за вмістом, а не лише за розширенням файлу.
- **Швидкий імпорт бібліотеки INPX** — задайте `InpxPath` у `TinyOPDS.config` (або `TINYOPDS_INPXPATH` у Docker/середовищі) як шлях до `.inpx`, щоб проіндексувати колекцію за метаданими `.inp` без відкривання архівів книг. Підтримуються як старий формат 14/15 полів, так і новіший 18-польовий з нумерованим `structure.info`; `.inp` декодуються як UTF-8 з відкатом на CP1251; видалені, пошкоджені та непідтримувані записи пропускаються; жанрові теги Flibusta, відсутні в старій таксономії, зіставляються з канонічними (наприклад, `popadancy` → `Попаданцы`) або реєструються автоматично замість того, щоб бути відкинутими. Для кожного `.inp` зберігається відбиток, тому повторні сканування імпортують лише нові або змінені файли. Перший імпорт масово прибирає/відновлює індекси й тригери та перебудовує FTS-індекс. На тестовій колекції з 580 925 книг (~96 ГБ PPMd-архівів) імпорт метаданих зайняв близько 70–85 с на локальному ПК (повторний запуск ~2 с), база ~750 МБ, RSS ~365 МБ. Корінь бібліотеки — `LibraryPath`; якщо він порожній, використовується папка з файлом `.inpx`. Архіви можуть лежати в корені бібліотеки або в підпапках (`.zip` чи `.7z`), шляхи обчислюються відносно кореня бібліотеки.
- **Ліниві анотації** — в індексі INPX анотацій немає. Вони читаються з FB2/EPUB усередині архіву під час першого показу та кешуються в SQLite (`Books.AnnotationResolved`). Перше відкриття сторінки може тривати кілька секунд, поки вилучаються анотації; повторні відкриття миттєві. Наявні бази мігрують автоматично. Обкладинки/завантаження книг, архів яких ще не завантажено, повертають 404, а обкладинка-заглушка не кешується; щойно архів з'являється в папці бібліотеки (корінь або підпапка, `.zip` чи `.7z`), обкладинки й завантаження працюють без повторного імпорту.
- **Виправлення OPDS і читача** — записи книг містять `<summary>` разом із `<content>` із відкатом на анотацію з тіла FB2, якщо немає `<annotation>`; назви файлів обкладинок EPUB нормалізуються, дублікати записів обкладинки в ZIP обробляються; відсутні значки категорій замінюються наявними; веб-читач визначає формат за вмістом (MIME sniffing); конвертація EPUB/MOBI покращена; у розділі автор → серії книги FB2 показуються для всіх OPDS-клієнтів (з пропозицією конвертації в EPUB, якщо FB2 не заявлено), автори із серіями завжди відкривають сторінку серій/автора, а назви серій із `/` або `+` відкриваються правильно; книга може належати до кількох серій (авторські та видавничі послідовності з FB2 і кілька рядків серій в INPX), усі її серії показуються в записах OPDS, а двокрапки в назвах серій (наприклад, `Коты-Воители: Воители`) зберігаються.

- **Безпечний переімпорт INPX і очищення** — коли `.inp` змінюється (або змінюється формат імпорту), кешовані анотації, `AddedDate` та історія завантажень незмінених книг зберігаються під час переімпорту. Перший імпорт INPX не позначає всю колекцію як новинки; поточна дата ставиться лише книгам, доданим пізнішими імпортами. Невикористані автори, серії та перекладачі видаляються, а FTS-індекс перебудовується. Очищення сиріт також виконується, коли каталог уже актуальний.

- **Швидкість OPDS** — каталоги серій і авторів сортуються та пагінуються в SQL (зв’язки завантажуються лише для видимої сторінки), підрахунок серій автора згрупований у SQL, `author-sequence` має пагінацію, а сторінка пошуку OPDS використовує налаштований розмір замість 1000 записів. Вилучення анотацій дедуплікується між одночасними запитами; фонове попереднє завантаження наступної сторінки типово вимкнене (`TINYOPDS_ANNOTATION_PREFETCH=1` вмикає його, споживання пам’яті зростає).

Приклад розташування INPX:

```
/books/
  flibusta_fb2_local_v2.inpx
  fb2.Flibusta.Net/
    f.fb2-173909-177717.zip
    ...
```

Задайте `InpxPath=/books/flibusta_fb2_local_v2.inpx` (і `LibraryPath=/books`, якщо ваша збірка не використовує теку INPX за замовчуванням). Анотацій в INPX немає; вони завантажуються на вимогу з архівів, як описано вище.

## Що нового у 3.23

- **Веб-читач пам'ятає, де ви зупинилися**, у кожній книзі та відкриває її там. Місце зберігається як абзац угорі екрана, тому не збивається при зміні шрифту, полів, розміру вікна чи перекладі сторінки. Його зберігає браузер: телефон і комп'ютер пам'ятають кожен своє
- **Примітки**: позначки приміток пишуться як у книзі («[3]» лишається «[3]»), віконце примітки помітно відрізняється від сторінки в кожній темі, на телефоні у примітки є ручка, як у шторок Android
- **Значок сайту на телефонах**: значок TinyOPDS показується в мобільних браузерах і на домашньому екрані (він був за входом і замалий для них)

## Що нового у 3.22

- **Примітки у веб-читачі**: позначки приміток показуються над рядком, клік показує примітку у віконці біля позначки; на телефоні примітка з'являється внизу на кілька секунд, дотик до довгої примітки відкриває її повністю, а **Назад до тексту** повертає назад. Примітки також показуються після тексту, як у паперовій книзі. FB2 та EPUB
- **Обкладинки нової версії книги**: книга, видалена й завантажена знову (переклад у процесі), показує нову обкладинку в браузері та програмах для читання; обкладинки зберігаються браузером, тому списки книг відкриваються швидше
- Веб-читач показує верхні та нижні індекси (H₂O, x²); книги EPUB з горизонтальними лініями знову відкриваються
- Виправлення, випущені як оновлення 3.21: книга кількох авторів показує свого першого автора (а не першого за алфавітом); запити через тунель (Cloudflare) більше не вважаються невдалими входами і не призводять до бану

Перший візит ще раз завантажить усі обкладинки: їхні адреси змінилися.

## Що нового у 3.21

- **Пошук знаходить назви та імена з «ё»**, коли ви вводите «е», і навпаки («желтые короли» знаходить «Жёлтые короли»)
- **Перегляд авторів миттєвий**: перші літери та списки авторів беруться з пам'яті, без паузи після простою програми; автори нових книг з'являються одразу після сканування
- **Захист паролем**: програми для читання залишаються авторизованими після перезапуску чи оновлення (FBReader втрачав пошук), телефони зі змінною IPv6-адресою впізнаються; невдалим входом і причиною бану вважається лише неправильний пароль, бан тепер діє 24 години і зберігається після перезапуску
- **Новий рівень журналу «Входи та помилки»** - журнал достатньо малий, щоб тримати його ввімкненим; журнал ротується при 10 МБ

Перший запуск перебудовує пошуковий індекс (від кількох секунд до хвилини на великій бібліотеці).

## Що нового у 3.20

- **Завантаження книг з веб-інтерфейсу** - додавайте FB2, EPUB або запаковану книгу з телефона чи іншого комп'ютера: подвійне клацання (подвійний дотик) по логотипу в шапці сторінки. Завантажені книги потрапляють до підпапки `Uploads` бібліотеки, у розділ **Додані книги** і можуть бути видалені з веб-інтерфейсу. Типово вимкнено, див. [Завантаження книг](https://github.com/sensboston/tinyopds/wiki/Uploads_uk)
- **Автоматичне оновлення** (Windows, за бажанням) - новий реліз завантажується, перевіряється за SHA-256 і встановлюється з перезапуском; перевірка оновлень також знаходить патч-релізи і повторює пропущене сповіщення щодня
- **Серії** - книга показується в усіх своїх серіях, а варіанти назви однієї серії (регістр, ё/е, пробіли, крапка в кінці) об'єднуються; наявна база виправляється під час першого запуску, пересканування додає книгам пропущену другу серію
- **Обкладинки EPUB** з пробілами чи іншими закодованими символами в назві файлу зображення показуються
- **Вікно програми** зберігає розмір і положення після зміни дисплея (режим очікування телевізора, віддалений робочий стіл), клацання по значку в треї виводить його наперед

Оновлення з 3.18 не потребує пересканування.

## TinyOPDS отримав революційне оновлення!

Після встановлення цього релізу (3.18) я наполегливо рекомендую видалити файл бази даних (books.sqlite) і просканувати бібліотеку заново.

**TinyOPDS 3.18** - результат інтенсивної розробки, в ході якої **переписано понад 85% коду**. Головна зміна - перехід від зберігання даних в пам'яті до використання **стандартного SQL рушія**, що відкриває шлях до портування на будь-які серверні платформи.

### Ключові зміни версії 3.18:

- **SQLite база даних** - замість завантаження всієї бібліотеки в пам'ять тепер використовується стандартний SQL рушій з повнотекстовим пошуком FTS5
- **Сучасний веб-інтерфейс** - повноцінний вбудований веб-сайт з красивим дизайном, адаптивною версткою та підтримкою пагінації для великих колекцій
- **Універсальна веб-читалка** - унікальний вбудований рідер для FB2 та EPUB файлів, доступний через браузер, з функціональністю на рівні спеціалізованих додатків (теми, налаштування шрифтів, закладки)
- **Революційний пошук** - унікальна комбінація російського/англійського Soundex та інтелектуальної транслітерації дозволяє знаходити "Достоєвський" за запитом "Дастаєвський" або "Dostoevsky" і навпаки, а також виправляє друкарські помилки
- **Радикальне зниження споживання пам'яті** - з 1.6GB до 120-150MB для бібліотеки з 500,000 книг (з невеликою бібліотекою на 80000 книг, програма працює навіть на Raspberry Pi Zero 2 W з 1GB RAM!)
- **Інтелектуальне сканування** - автоматичне визначення та видалення дублікатів зі збереженням кращих версій
- **Перероблений HTTP сервер** - тепер ефективно обробляє паралельні запити від множини клієнтів
- **TinyOPDSCLI** - консольна версія перейменована та модернізована для сучасних стандартів
- **Проста установка** - в консольну версію додані інсталятори для Linux та macOS, що не потребують знання командного рядка
- **Багатомовна підтримка** - інтерфейс програми та вбудованого веб-сайту локалізовані для 7 мов

### Реальні показники:

| Метрика | Версія 2.x | Версія 3.x |
|---------|------------|------------|
| Архітектура | Все в пам'яті | SQL рушій |
| RAM для 500K книг | ~1.6 GB | ~120-150 MB |
| Веб-інтерфейс | Базовий | Сучасний з пагінацією |
| Читалка книг | Ні | FB2 + EPUB |
| Паралельні запити | Обмежено | До 100 клієнтів |
| Пошук з помилками | Ні | Є |
| Транслітерація | Ні | Є |
| Дублікати | Зберігаються | Автовидалення |
| Інсталятори | Windows | Windows, Linux, macOS, Docker |

### Системні вимоги

- **.NET Framework 4.8** (Windows) або **Mono 6.0+** (Linux/macOS)
- **2+ GB RAM** мінімум (для великих бібліотек на 500000 книг і більше)
- **10 MB** для додатку + **2GB** для бази даних книг великої бібліотеки

### Docker для NAS (бета)

TinyOPDS CLI доступний у вигляді Docker-образу [sensboston/tinyopds](https://hub.docker.com/r/sensboston/tinyopds) (amd64 і arm64, також `ghcr.io/sensboston/tinyopds`) для Synology, QNAP, CasaOS та інших NAS. Бібліотека сканується при запуску, нові книги, скопійовані в папку бібліотеки, з'являються самі.

```yaml
services:
  tinyopds:
    image: sensboston/tinyopds:latest
    ports:
      - "8080:8080"
    volumes:
      - /volume1/books:/books:ro
      - /volume1/docker/tinyopds:/data
    environment:
      - PUID=1026
      - PGID=100
      - TINYOPDS_LANGUAGE=uk
    restart: unless-stopped
```

Веб-інтерфейс: `http://<адреса NAS>:8080/`, OPDS-каталог: `http://<адреса NAS>:8080/opds`. Покрокове встановлення для різних NAS: [Docker (NAS)](https://github.com/sensboston/tinyopds/wiki/Docker_uk).

> Образ ще не перевірявся на справжніх NAS (тільки автоматичні тести на Linux amd64/arm64 і демо CasaOS). Якщо ви запустили його на NAS, повідомте, будь ласка, модель і результати в [issues](https://github.com/sensboston/tinyopds/issues).

### Документація

Детальна документація, інструкції з установки та налаштування доступні в [Wiki проекту](https://github.com/sensboston/tinyopds/wiki)

### Підтримка розробки

Якщо TinyOPDS допоміг організувати вашу бібліотеку, можете підтримати розробку - посилання на донати знаходяться праворуч на сторінці.

---

## TinyOPDS 3.24
Легкий, но мощный OPDS сервер для домашних библиотек

TinyOPDS - это простой OPDS сервер, написанный на C#. Работает на Windows, Linux и macOS через .NET или Mono.

## Что нового в 3.24

- **Имена файлов скачанных книг**: книги можно скачивать с именами их файлов в библиотеке (`Пушкин - Капитанская дочка.epub`) вместо автора и названия латиницей (`Pushkin_Aleksandr_Sergeevich_Kapitanskaya_dochka.epub`). По умолчанию выключено: параметр `OriginalFileNames` в файле настроек или `TINYOPDS_ORIGINALFILENAMES=true` в Docker. Полезно, если читалка сопоставляет книги по имени файла, например синхронизация прогресса KOReader

## Дополнения этого форка: 7z/PPMd, WebP и коллекции INPX

Этот форк TinyOPDS добавляет поддержку больших коллекций Flibusta/Librusec и дополнительных форматов:

- **Архивы 7z и ZIP с PPMd** — FB2/EPUB и обложки могут храниться в `.7z` и в ZIP-архивах с PPMd/BZip2/LZMA/Deflate64 (паки Flibusta FB2 используют PPMd). Чтение идёт через внешний `7z` CLI, если он доступен (быстрее и поддерживает все форматы), с откатом на SharpCompress. Docker-образ включает `p7zip-full`. На Windows положите `7z.exe`/`7za.exe`/`7zz.exe` рядом с `TinyOPDS.exe`, установите 7-Zip или задайте `TINYOPDS_SEVENZIPPATH`; поиск также проверяет `PATH` и `C:\Program Files\7-Zip`. Параллельное извлечение по умолчанию использует 4 потока (`TINYOPDS_7ZIP_CONCURRENCY`).
- **Обложки WebP** — изображения WebP декодируются через libwebp (встроенные `libwebpdecoder-3.dll` для Windows x86/x64, `libwebp7` в Docker); формат определяется по содержимому, а не только по расширению файла.
- **Быстрый импорт библиотеки INPX** — укажите `InpxPath` в `TinyOPDS.config` (или `TINYOPDS_INPXPATH` в Docker/окружении) на файл `.inpx`, чтобы проиндексировать коллекцию по метаданным `.inp` без открытия архивов книг. Поддерживаются старый формат 14/15 полей и новый 18-польный с нумерованным `structure.info`; `.inp` декодируются как UTF-8 с откатом на CP1251; удалённые, битые и неподдерживаемые записи пропускаются; жанровые теги Flibusta, отсутствующие в старой таксономии, сопоставляются с каноническими (например, `popadancy` → `Попаданцы`) или регистрируются автоматически вместо отбрасывания. Для каждого `.inp` хранится отпечаток, поэтому повторное сканирование импортирует только новые или изменённые файлы. Первый импорт массово снимает/восстанавливает индексы и триггеры и перестраивает FTS-индекс. На тестовой коллекции из 580 925 книг (~96 ГБ PPMd-архивов) импорт метаданных занял около 70–85 с на локальном ПК (повторный запуск ~2 с), база ~750 МБ, RSS ~365 МБ. Корень библиотеки — `LibraryPath`; если он пуст, используется папка с файлом `.inpx`. Архивы могут лежать в корне библиотеки или в подпапках (`.zip` или `.7z`), пути вычисляются относительно корня библиотеки.
- **Ленивые аннотации** — в индексе INPX аннотаций нет. Они читаются из FB2/EPUB внутри архива при первом показе и кешируются в SQLite (`Books.AnnotationResolved`). Первое открытие страницы может занять несколько секунд, пока извлекаются аннотации; повторные открытия мгновенные. Существующие базы мигрируют автоматически. Обложки/скачивание книг, архив которых ещё не скачан, возвращают 404, а обложка-заглушка не кешируется; как только архив появляется в папке библиотеки (корень или подпапка, `.zip` или `.7z`), обложки и скачивание работают без повторного импорта.
- **Исправления OPDS и читалки** — записи книг содержат `<summary>` вместе с `<content>` с откатом на аннотацию из тела FB2, если нет `<annotation>`; имена файлов обложек EPUB нормализуются, дубликаты записей обложки в ZIP обрабатываются; отсутствующие значки категорий заменяются существующими; веб-читалка определяет формат по содержимому (MIME sniffing); конвертация EPUB/MOBI улучшена; в разделе автор → серии книги FB2 показываются для всех OPDS-клиентов (с предложением конвертации в EPUB, если FB2 не заявлен), авторы с сериями всегда открывают страницу серий/автора, а названия серий с `/` или `+` открываются корректно; книга может относиться к нескольким сериям (авторские и издательские последовательности из FB2 и несколько строк серий в INPX), все её серии показываются в записях OPDS, а двоеточия в названиях серий (например, `Коты-Воители: Воители`) сохраняются.

- **Безопасный переимпорт INPX и очистка** — при изменении `.inp` (или формата импорта) кешированные аннотации, `AddedDate` и история скачиваний неизменённых книг сохраняются при переимпорте. Первичный импорт INPX не помечает всю коллекцию как новинки; текущая дата ставится только книгам, добавленным последующими импортами. Неиспользуемые авторы, серии и переводчики удаляются, а FTS-индекс перестраивается. Очистка сирот также выполняется, когда каталог уже актуален.

- **Скорость OPDS** — каталоги серий и авторов сортируются и пагинируются в SQL (связи загружаются только для видимой страницы), подсчёт серий автора группируется в SQL, у `author-sequence` есть пагинация, а поиск OPDS использует настроенный размер страницы вместо 1000 записей. Извлечение аннотаций дедуплицируется между одновременными запросами; фоновая предзагрузка следующей страницы по умолчанию выключена (`TINYOPDS_ANNOTATION_PREFETCH=1` включает её, потребление памяти растёт).

Пример расположения INPX:

```
/books/
  flibusta_fb2_local_v2.inpx
  fb2.Flibusta.Net/
    f.fb2-173909-177717.zip
    ...
```

Задайте `InpxPath=/books/flibusta_fb2_local_v2.inpx` (и `LibraryPath=/books`, если ваша сборка не использует папку INPX по умолчанию). Аннотаций в INPX нет; они загружаются по требованию из архивов, как описано выше.

## Что нового в 3.23

- **Веб-читалка помнит, где вы остановились**, в каждой книге и открывает её там. Место хранится как абзац вверху экрана, поэтому не сбивается при смене шрифта, полей, размера окна или переводе страницы. Его хранит браузер: телефон и компьютер помнят каждый своё
- **Примечания**: значки примечаний пишутся как в книге («[3]» остаётся «[3]»), окошко примечания заметно отличается от страницы в каждой теме, на телефоне у примечания есть ручка, как у шторок Android
- **Значок сайта на телефонах**: значок TinyOPDS показывается в мобильных браузерах и на домашнем экране (он был за входом и слишком мал для них)

## Что нового в 3.22

- **Примечания в веб-читалке**: значки примечаний показываются над строкой, клик показывает примечание в окошке у значка; на телефоне примечание появляется внизу на несколько секунд, касание длинного примечания открывает его целиком, а **Назад к тексту** возвращает обратно. Примечания также показываются после текста, как в бумажной книге. FB2 и EPUB
- **Обложки новой версии книги**: книга, удалённая и загруженная снова (перевод в процессе), показывает новую обложку в браузере и в программах для чтения; обложки сохраняются браузером, поэтому списки книг открываются быстрее
- Веб-читалка показывает верхние и нижние индексы (H₂O, x²); книги EPUB с горизонтальными линиями снова открываются
- Исправления, выпущенные как обновления 3.21: книга нескольких авторов показывает своего первого автора (а не первого по алфавиту); запросы через туннель (Cloudflare) больше не считаются неудачными входами и не приводят к бану

Первое посещение ещё раз загрузит все обложки: их адреса изменились.

## Что нового в 3.21

- **Поиск находит названия и имена с «ё»**, когда вы вводите «е», и наоборот («желтые короли» находит «Жёлтые короли»)
- **Просмотр авторов мгновенный**: первые буквы и списки авторов берутся из памяти, без паузы после простоя программы; авторы новых книг появляются сразу после сканирования
- **Защита паролем**: программы для чтения остаются авторизованными после перезапуска или обновления (FBReader терял поиск), телефоны с меняющимся IPv6-адресом узнаются; неудачным входом и причиной бана считается только неверный пароль, бан теперь действует 24 часа и сохраняется после перезапуска
- **Новый уровень журнала «Входы и ошибки»** - журнал достаточно мал, чтобы держать его включённым; журнал ротируется при 10 МБ

Первый запуск перестраивает поисковый индекс (от нескольких секунд до минуты на большой библиотеке).

## Что нового в 3.20

- **Загрузка книг из веб-интерфейса** - добавляйте FB2, EPUB или запакованную книгу с телефона или другого компьютера: двойной щелчок (двойное касание) по логотипу в шапке страницы. Загруженные книги попадают в подпапку `Uploads` библиотеки, в раздел **Добавленные книги** и могут быть удалены из веб-интерфейса. По умолчанию выключено, см. [Загрузка книг](https://github.com/sensboston/tinyopds/wiki/Uploads_ru)
- **Автоматическое обновление** (Windows, по желанию) - новый релиз скачивается, проверяется по SHA-256 и устанавливается с перезапуском; проверка обновлений также находит патч-релизы и повторяет пропущенное уведомление ежедневно
- **Серии** - книга показывается во всех своих сериях, а варианты названия одной серии (регистр, ё/е, пробелы, точка в конце) объединяются; существующая база исправляется при первом запуске, пересканирование добавляет книгам пропущенную вторую серию
- **Обложки EPUB** с пробелами или другими закодированными символами в имени файла изображения показываются
- **Окно программы** сохраняет размер и положение после смены дисплея (режим ожидания телевизора, удалённый рабочий стол), щелчок по значку в трее выводит его на передний план

Обновление с 3.18 не требует пересканирования.

## TinyOPDS получил революционное обновление!

После установки этого релиза (3.18) я настоятельно рекомендую удалить файл базы данных (books.sqlite) и просканировать базу заново

**TinyOPDS 3.18** - результат интенсивной разработки, в ходе которой **переписано более 85% кода**. Главное изменение - переход от хранения данных в памяти к использованию **стандартного SQL движка**, что открывает путь к портированию на любые серверные платформы.

### Ключевые изменения версии 3.18:

- **SQLite база данных** - вместо загрузки всей библиотеки в память теперь используется стандартный SQL движок с полнотекстовым поиском FTS5
- **Современный веб-интерфейс** - полноценный встроенный веб-сайт с красивым дизайном, адаптивной вёрсткой и поддержкой пагинации для больших коллекций
- **Универсальная веб-читалка** - уникальный встроенный ридер для FB2 и EPUB файлов, доступный через браузер, с функциональностью на уровне специализированных приложений (темы, настройка шрифтов, закладки)
- **Революционный поиск** - уникальная комбинация русского/английского Soundex и интеллектуальной транслитерации позволяет находить "Достоевский" по запросу "Дастаевский" или "Dostoevsky" и наоборот, а также исправляет опечатки
- **Радикальное снижение потребления памяти** - с 1.6GB до 120-150MB для библиотеки из 500,000 книг (с небольшой библиотекой на 80000 книг, программа работает даже на Raspberry Pi Zero 2 W с 1GB RAM!)
- **Интеллектуальное сканирование** - автоматическое определение и удаление дубликатов с сохранением лучших версий
- **Переработанный HTTP сервер** - теперь эффективно обрабатывает параллельные запросы от множества клиентов
- **TinyOPDSCLI** - консольная версия переименована и модернизирована для современных стандартов
- **Простая установка** - в консольную версию добавлены инсталляторы для Linux и macOS, не требующие знания командной строки
- **Мультиязычная поддержка** - интерфейс программы и встроенного веб-сайта локализованы для 7 языков

### Реальные показатели:

| Метрика | Версия 2.x | Версия 3.x |
|---------|------------|------------|
| Архитектура | Всё в памяти | SQL движок |
| RAM для 500K книг | ~1.6 GB | ~120-150 MB |
| Веб-интерфейс | Базовый | Современный с пагинацией |
| Читалка книг | Нет | FB2 + EPUB |
| Параллельные запросы | Ограниченно | До 100 клиентов |
| Поиск с опечатками | Нет | Есть |
| Транслитерация | Нет | Есть |
| Дубликаты | Хранятся | Автоудаление |
| Инсталляторы | Windows | Windows, Linux, macOS, Docker |

### Системные требования

- **.NET Framework 4.8** (Windows) или **Mono 6.0+** (Linux/macOS)
- **2+ GB RAM** минимум (для больших библиотек на 500000 книг и больше)
- **10 MB** для приложения + **2GB** для базы данных книг большой библиотеки

### Docker для NAS (бета)

TinyOPDS CLI доступен в виде Docker-образа [sensboston/tinyopds](https://hub.docker.com/r/sensboston/tinyopds) (amd64 и arm64, также `ghcr.io/sensboston/tinyopds`) для Synology, QNAP, CasaOS и других NAS. Библиотека сканируется при запуске, новые книги, скопированные в папку библиотеки, появляются сами.

```yaml
services:
  tinyopds:
    image: sensboston/tinyopds:latest
    ports:
      - "8080:8080"
    volumes:
      - /volume1/books:/books:ro
      - /volume1/docker/tinyopds:/data
    environment:
      - PUID=1026
      - PGID=100
      - TINYOPDS_LANGUAGE=ru
    restart: unless-stopped
```

Веб-интерфейс: `http://<адрес NAS>:8080/`, OPDS-каталог: `http://<адрес NAS>:8080/opds`. Пошаговая установка для разных NAS: [Docker (NAS)](https://github.com/sensboston/tinyopds/wiki/Docker_ru).

> Образ ещё не проверялся на настоящих NAS (только автоматические тесты на Linux amd64/arm64 и демо CasaOS). Если вы запустили его на NAS, сообщите, пожалуйста, модель и результаты в [issues](https://github.com/sensboston/tinyopds/issues).

### Документация

Подробная документация, инструкции по установке и настройке доступны в [Wiki проекта](https://github.com/sensboston/tinyopds/wiki)

### Поддержка разработки

Если TinyOPDS помог организовать вашу библиотеку, можете поддержать разработку - ссылки на донаты находятся справа на странице.
