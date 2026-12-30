/*
 * This file is part of TinyOPDS server project
 * https://github.com/sensboston/tinyopds
 *
 * Copyright (c) 2013-2025 SeNSSoFT
 * SPDX-License-Identifier: MIT
 *
 * This module defines the OPDS BookCatalog class
 * FIXED: Display correct sequence numbers when browsing by series
 *
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

using TinyOPDS.Data;

namespace TinyOPDS.OPDS
{
    public class BooksCatalog
    {
        private enum SearchFor
        {
            Sequence,
            Genre,
            Title,
        }

        /// <summary>
        /// Returns books catalog by selected sequence (series)
        /// </summary>
        /// <param name="sequence"></param>
        /// <returns></returns>
        public XDocument GetCatalogBySequence(string sequence, bool fb2Only, int threshold = 100)
        {
            return GetCatalog(sequence, SearchFor.Sequence, fb2Only, threshold, false);
        }

        /// <summary>
        /// Returns books catalog by selected genre
        /// </summary>
        /// <param name="author"></param>
        /// <returns></returns>
        public XDocument GetCatalogByGenre(string genre, bool fb2Only, int threshold = 100)
        {
            return GetCatalog(genre, SearchFor.Genre, fb2Only, threshold, false);
        }

        /// <summary>
        /// Returns books catalog by selected title
        /// </summary>
        /// <param name="title">Title to search for</param>
        /// <param name="fb2Only">FB2 only flag</param>
        /// <param name="pageNumber">Page number</param>
        /// <param name="threshold">Items per page</param>
        /// <param name="isOpenSearch">Whether this is OpenSearch (enables Soundex)</param>
        /// <returns></returns>
        public XDocument GetCatalogByTitle(string title, bool fb2Only, int pageNumber = 0, int threshold = 100, bool isOpenSearch = false)
        {
            return GetCatalog(title, SearchFor.Title, fb2Only, threshold, isOpenSearch);
        }

        /// <summary>
        /// Returns books catalog for specific search
        /// </summary>
        /// <param name="searchPattern">Keyword to search</param>
        /// <param name="searchFor">Type of search</param>
        /// <param name="acceptFB2">Client can accept fb2 files</param>
        /// <param name="threshold">Items per page</param>
        /// <param name="isOpenSearch">Whether this is OpenSearch (enables Soundex)</param>
        /// <returns></returns>
        private XDocument GetCatalog(string searchPattern, SearchFor searchFor, bool acceptFB2, int threshold = 100, bool isOpenSearch = false)
        {
            int pageNumber = 0;
            if (!string.IsNullOrEmpty(searchPattern))
            {
                // Pagination is appended as a raw "/N" suffix; a literal slash in a series name
                // is URL-encoded as %2F, so split the suffix before decoding the name.
                int pageSlash = searchPattern.LastIndexOf('/');
                if (pageSlash > 0)
                {
                    int parsedPage;
                    if (int.TryParse(searchPattern.Substring(pageSlash + 1), out parsedPage) && parsedPage >= 0)
                    {
                        pageNumber = parsedPage;
                        searchPattern = searchPattern.Substring(0, pageSlash);
                    }
                }
                searchPattern = Utils.UrlDecode(searchPattern);
            }

            // Create proper title based on search type
            string feedTitle;
            switch (searchFor)
            {
                case SearchFor.Sequence:
                    feedTitle = Localizer.Text("Books in series: ") + searchPattern;
                    break;
                case SearchFor.Genre:
                    bool useRu = Properties.Settings.Default.Language.Equals("ru") || Properties.Settings.Default.Language.Equals("uk");
                    string genreName = searchPattern;
                    foreach (var mainGenre in Library.FB2Genres)
                    {
                        // Check if searchPattern is a subgenre tag
                        var subgenre = mainGenre.Subgenres.FirstOrDefault(sg => sg.Tag.Equals(searchPattern));
                        if (subgenre != null)
                        {
                            genreName = useRu ? subgenre.Translation : subgenre.Name;
                            break;
                        }
                    }
                    feedTitle = Localizer.Text("Books by genre: ") + genreName;
                    break;
                case SearchFor.Title:
                    if (isOpenSearch)
                    {
                        // For OpenSearch, show search results title
                        feedTitle = string.Format(Localizer.Text("Search results for books: «{0}»"), searchPattern);
                    }
                    else
                    {
                        // For navigation, show books starting with
                        feedTitle = string.Format(Localizer.Text("Books starting with «{0}»"), searchPattern);
                    }
                    break;
                default:
                    feedTitle = Localizer.Text("Books catalog");
                    break;
            }

            XDocument doc = new XDocument(
                // Add root element and namespaces
                new XElement("feed", new XAttribute(XNamespace.Xmlns + "dc", Namespaces.dc), new XAttribute(XNamespace.Xmlns + "os", Namespaces.os), new XAttribute(XNamespace.Xmlns + "opds", Namespaces.opds),
                    new XElement("id", "tag:books"),
                    new XElement("title", feedTitle),  // Use dynamic title based on search type
                    new XElement("updated", DateTime.UtcNow.ToUniversalTime()),
                    new XElement("icon", "/icons/books.ico"),
                    // Add links
                    Links.opensearch, Links.search, Links.start)
                );

            // Get books
            string catalogType = string.Empty;
            List<Book> books = new List<Book>();
            bool sequencePrePaginated = false;
            int totalBooks = 0;
            switch (searchFor)
            {
                case SearchFor.Sequence:
                    // Sequence page is ordered/limited in SQL; relations are loaded only for this page
                    sequencePrePaginated = true;
                    books = Library.GetBooksBySequencePage(searchPattern, pageNumber * threshold, threshold, true, out totalBooks);
                    catalogType = "/sequence/" + Uri.EscapeDataString(searchPattern);
                    break;
                case SearchFor.Genre:
                    // Genre may contain tens of thousands of books: relations are loaded below for the current page only
                    books = Library.GetBooksByGenre(searchPattern, false);
                    catalogType = "/genre/" + Uri.EscapeDataString(searchPattern);
                    break;
                case SearchFor.Title:
                    // Transliteration fallback (only when nothing found) is handled by the repository
                    books = Library.GetBooksByTitle(searchPattern, isOpenSearch);
                    break;
            }

            // Sort books based on search type
            if (searchFor == SearchFor.Sequence)
            {
                if (!sequencePrePaginated)
                    books = books.OrderBy(b => b.NumberInSequence).ToList();
            }
            else if (searchFor == SearchFor.Title && isOpenSearch)
            {
                // For OpenSearch title search, prioritize titles starting with search pattern
                string lowerPattern = searchPattern.ToLower();
                books = books
                    .OrderBy(b =>
                    {
                        string lowerTitle = b.Title.ToLower();
                        // Priority 1: Exact match
                        if (lowerTitle == lowerPattern) return 0;
                        // Priority 2: Starts with search pattern
                        if (lowerTitle.StartsWith(lowerPattern)) return 1;
                        // Priority 3: Word boundary match (space before pattern)
                        if (lowerTitle.Contains(" " + lowerPattern)) return 2;
                        // Priority 4: Contains anywhere
                        return 3;
                    })
                    .ThenBy(b => b.Title, new OPDSComparer(Properties.Settings.Default.SortOrder > 0))
                    .ToList();
            }
            else
            {
                // Default: sort by title
                books = books.OrderBy(b => b.Title, new OPDSComparer(Properties.Settings.Default.SortOrder > 0)).ToList();
            }

            int startIndex;
            int endIndex;
            if (sequencePrePaginated)
            {
                startIndex = 0;
                endIndex = books.Count;
            }
            else
            {
                startIndex = pageNumber * threshold;
                endIndex = startIndex + ((books.Count / threshold == 0) ? books.Count : Math.Min(threshold, books.Count - startIndex));
                totalBooks = books.Count;
            }

            if ((searchFor == SearchFor.Genre || searchFor == SearchFor.Title) && startIndex < books.Count)
                Library.LoadBooksRelations(books.GetRange(startIndex, Math.Min(endIndex, books.Count) - startIndex));

            if (sequencePrePaginated)
            {
                Library.LoadAnnotations(books);
            }
            else if (startIndex < books.Count && endIndex > startIndex)
            {
                Library.LoadAnnotations(books.GetRange(startIndex, Math.Min(endIndex, books.Count) - startIndex));
            }

            if (searchFor == SearchFor.Title)
            {
                if ((pageNumber + 1) * threshold < totalBooks)
                {
                    catalogType = string.Format("/search?searchType=books&searchTerm={0}&pageNumber={1}", Uri.EscapeDataString(searchPattern), pageNumber + 1);
                    doc.Root.Add(new XElement("link",
                                    new XAttribute("href", catalogType),
                                    new XAttribute("rel", "next"),
                                    new XAttribute("type", "application/atom+xml;profile=opds-catalog")));
                }
            }
            else if ((pageNumber + 1) * threshold < totalBooks)
            {
                catalogType += "/" + (pageNumber + 1);
                doc.Root.Add(new XElement("link",
                                new XAttribute("href", catalogType),
                                new XAttribute("rel", "next"),
                                new XAttribute("type", "application/atom+xml;profile=opds-catalog")));

            }

            bool useCyrillic = Properties.Settings.Default.SortOrder > 0;


            // Add catalog entries
            for (int i = startIndex; i < endIndex; i++)
            {
                Book book = books.ElementAt(i);

                XElement entry =
                    new XElement("entry",
                        new XElement("updated", DateTime.UtcNow.ToUniversalTime()),
                        new XElement("id", "tag:book:" + book.ID),
                        new XElement("title", book.Title)
                );

                // Author names are already canonical in database
                foreach (string author in book.Authors)
                {
                    entry.Add(
                        new XElement("author",
                            new XElement("name", author),
                            new XElement("uri", "/author-details/" + Uri.EscapeDataString(author)
                    )));
                }

                foreach (string genreStr in book.Genres)
                {
                    Genre genre = Library.GetGenreByTag(genreStr);
                    if (genre != null)
                        entry.Add(new XElement("category", new XAttribute("term", (useCyrillic ? genre.Translation : genre.Name)), new XAttribute("label", (useCyrillic ? genre.Translation : genre.Name))));
                }

                // Build a plain text content entry (translator(s), year, annotation etc.)
                string plainText = "";

                // Add annotation first
                if (!string.IsNullOrEmpty(book.Annotation))
                {
                    plainText = book.Annotation.Trim();
                }

                // Add translators on new line
                if (book.Translators.Count > 0)
                {
                    if (!string.IsNullOrEmpty(plainText)) plainText += "\n";
                    plainText += Localizer.Text("Translation:") + " " + string.Join(", ", book.Translators);
                }

                // Add year on new line
                if (book.PublicationYear > 0)
                {
                    if (!string.IsNullOrEmpty(plainText)) plainText += "\n";
                    plainText += Localizer.Text("Year of publication:") + " " + book.PublicationYear;
                }

                // Add series on new line: all series links of the book (author/publisher series)
                if (book.Sequences != null && book.Sequences.Count > 0)
                {
                    IEnumerable<BookSequenceInfo> sequencesToShow;
                    if (searchFor == SearchFor.Sequence)
                    {
                        var requestedSequence = book.Sequences.FirstOrDefault(s => s.Name == searchPattern);
                        sequencesToShow = requestedSequence != null
                            ? new[] { requestedSequence }
                            : Enumerable.Empty<BookSequenceInfo>();
                    }
                    else
                    {
                        sequencesToShow = book.Sequences;
                    }
                    foreach (var seq in sequencesToShow)
                    {
                        if (!string.IsNullOrEmpty(plainText)) plainText += "\n";
                        plainText += Localizer.Text("Series:") + " " + seq.Name;
                        if (seq.NumberInSequence > 0)
                            plainText += " #" + seq.NumberInSequence;
                    }
                }

                entry.Add(
                    new XElement(Namespaces.dc + "language", book.Language),
                    new XElement(Namespaces.dc + "format", book.BookType == BookType.FB2 ? "fb2+zip" : "epub+zip"),
                    new XElement("content", new XAttribute("type", "text"), plainText),
                    new XElement("summary", new XAttribute("type", "text"), plainText),
                    new XElement("format", book.BookType == BookType.EPUB ? "epub" : "fb2"),
                    new XElement("size", string.Format("{0} Kb", (int)book.DocumentSize / 1024))
                );

                entry.Add(
                    // Adding cover page and thumbnail links
                    new XElement("link", new XAttribute("href", book.CoverUrl), new XAttribute("rel", "http://opds-spec.org/image"), new XAttribute("type", "image/jpeg")),
                    new XElement("link", new XAttribute("href", book.CoverUrl), new XAttribute("rel", "x-stanza-cover-image"), new XAttribute("type", "image/jpeg")),
                    new XElement("link", new XAttribute("href", book.ThumbnailUrl), new XAttribute("rel", "http://opds-spec.org/thumbnail"), new XAttribute("type", "image/jpeg")),
                    new XElement("link", new XAttribute("href", book.ThumbnailUrl), new XAttribute("rel", "x-stanza-cover-image-thumbnail"), new XAttribute("type", "image/jpeg"))
                // Adding download links
                );

                // Add download links - NEW FORMAT WITHOUT FILENAME
                if (book.BookType == BookType.EPUB || (book.BookType == BookType.FB2 && !acceptFB2))
                {
                    entry.Add(new XElement("link",
                        new XAttribute("href", "/download/" + book.ID + "/epub"),
                        new XAttribute("rel", "http://opds-spec.org/acquisition/open-access"),
                        new XAttribute("type", "application/epub+zip")));
                }

                if (book.BookType == BookType.FB2)
                {
                    entry.Add(new XElement("link",
                        new XAttribute("href", "/download/" + book.ID + "/fb2"),
                        new XAttribute("rel", "http://opds-spec.org/acquisition/open-access"),
                        new XAttribute("type", "application/fb2+zip")));
                }

                // Add navigation links for author and series - author names already canonical
                foreach (string author in book.Authors)
                {
                    entry.Add(new XElement("link",
                                    new XAttribute("href", "/author-details/" + Uri.EscapeDataString(author)),
                                    new XAttribute("rel", "related"),
                                    new XAttribute("type", "application/atom+xml;profile=opds-catalog"),
                                    new XAttribute("title", string.Format(Localizer.Text("All books by author {0}"), author))));
                }

                // Navigation links for every series of the book
                if (book.Sequences != null)
                {
                    foreach (var sequence in book.Sequences)
                    {
                        if (string.IsNullOrEmpty(sequence.Name)) continue;
                        if (searchFor == SearchFor.Sequence && sequence.Name == searchPattern) continue;
                        entry.Add(new XElement("link",
                                     new XAttribute("href", "/sequence/" + Uri.EscapeDataString(sequence.Name)),
                                     new XAttribute("rel", "related"),
                                     new XAttribute("type", "application/atom+xml;profile=opds-catalog"),
                                     new XAttribute("title", string.Format(Localizer.Text("All books by series {0}"), sequence.Name))));
                    }
                }

                doc.Root.Add(entry);
            }

            // Warm annotations for the next page while the user reads the current one
            int nextOffset = (pageNumber + 1) * threshold;
            if (nextOffset < totalBooks)
            {
                if (sequencePrePaginated)
                {
                    Library.PrefetchSequenceAnnotations(searchPattern, nextOffset, threshold);
                }
                else if (searchFor == SearchFor.Genre || searchFor == SearchFor.Title)
                {
                    Library.PrefetchAnnotations(books.Skip(nextOffset).Take(threshold));
                }
            }
            return doc;
        }


        /// <summary>
        /// Returns books catalog by selected author and sequence
        /// Filters books to show only those from the specified author in the specified sequence
        /// </summary>
        /// <param name="author">Author name (URL-encoded)</param>
        /// <param name="sequence">Sequence name (URL-encoded)</param>
        /// <param name="acceptFB2">Client can accept FB2 files</param>
        /// <param name="threshold">Items per page</param>
        /// <returns>OPDS catalog document</returns>
        public XDocument GetCatalogByAuthorAndSequence(string author, string sequence, bool acceptFB2, int threshold = 100)
        {
            // Decode parameters; optional raw "/N" suffix is the page number
            if (!string.IsNullOrEmpty(author))
                author = Utils.UrlDecode(author);
            int pageNumber = 0;
            if (!string.IsNullOrEmpty(sequence))
            {
                int pageSlash = sequence.LastIndexOf('/');
                if (pageSlash > 0)
                {
                    int parsedPage;
                    if (int.TryParse(sequence.Substring(pageSlash + 1), out parsedPage) && parsedPage >= 0)
                    {
                        pageNumber = parsedPage;
                        sequence = sequence.Substring(0, pageSlash);
                    }
                }
                sequence = Utils.UrlDecode(sequence);
            }

            Log.WriteLine(LogLevel.Info, "GetCatalogByAuthorAndSequence: author='{0}', sequence='{1}', page={2}", author, sequence, pageNumber);

            // Create feed document with proper title showing both author and sequence
            XDocument doc = new XDocument(
                new XElement("feed",
                    new XAttribute(XNamespace.Xmlns + "dc", Namespaces.dc),
                    new XAttribute(XNamespace.Xmlns + "os", Namespaces.os),
                    new XAttribute(XNamespace.Xmlns + "opds", Namespaces.opds),
                    new XElement("id", "tag:author-sequence:" + author + ":" + sequence),
                    new XElement("title", string.Format("{0} - {1}", sequence, author)),
                    new XElement("updated", DateTime.UtcNow.ToUniversalTime()),
                    new XElement("icon", "/icons/books.ico"),
                    Links.opensearch, Links.search, Links.start)
            );

            int totalCount;
            List<Book> books = Library.GetBooksByAuthorAndSequencePage(author, sequence, pageNumber * threshold, threshold, out totalCount);

            Log.WriteLine(LogLevel.Info, "Found {0} of {1} books for author '{2}' in sequence '{3}'",
                books.Count, totalCount, author, sequence);

            string pageBaseUrl = "/author-sequence/" + Uri.EscapeDataString(author) + "/" + Uri.EscapeDataString(sequence);
            if ((pageNumber + 1) * threshold < totalCount)
            {
                doc.Root.Add(new XElement("link",
                    new XAttribute("href", pageBaseUrl + "/" + (pageNumber + 1)),
                    new XAttribute("rel", "next"),
                    new XAttribute("type", "application/atom+xml;profile=opds-catalog")));
            }
            if (pageNumber > 0)
            {
                doc.Root.Add(new XElement("link",
                    new XAttribute("href", pageBaseUrl + "/" + (pageNumber - 1)),
                    new XAttribute("rel", "previous"),
                    new XAttribute("type", "application/atom+xml;profile=opds-catalog")));
            }

            // Prepare for entry creation
            bool useCyrillic = Properties.Settings.Default.SortOrder > 0;

            Library.LoadAnnotations(books);
            if ((pageNumber + 1) * threshold < totalCount)
                Library.PrefetchAuthorSequenceAnnotations(author, sequence, (pageNumber + 1) * threshold, threshold);

            // Add book entries
            foreach (Book book in books)
            {
                XElement entry = new XElement("entry",
                    new XElement("updated", DateTime.UtcNow.ToUniversalTime()),
                    new XElement("id", "tag:book:" + book.ID),
                    new XElement("title", book.Title)
                );

                // Add authors
                foreach (string authorName in book.Authors)
                {
                    entry.Add(
                        new XElement("author",
                            new XElement("name", authorName),
                            new XElement("uri", "/author-details/" + Uri.EscapeDataString(authorName))
                    ));
                }

                // Add genres
                foreach (string genreStr in book.Genres)
                {
                    Genre genre = Library.GetGenreByTag(genreStr);
                    if (genre != null)
                        entry.Add(new XElement("category",
                            new XAttribute("term", (useCyrillic ? genre.Translation : genre.Name)),
                            new XAttribute("label", (useCyrillic ? genre.Translation : genre.Name))));
                }

                // Build content text
                string plainText = "";

                if (!string.IsNullOrEmpty(book.Annotation))
                {
                    plainText = book.Annotation.Trim();
                }

                if (book.Translators.Count > 0)
                {
                    if (!string.IsNullOrEmpty(plainText)) plainText += "\n";
                    plainText += Localizer.Text("Translation:") + " " + string.Join(", ", book.Translators);
                }

                if (book.PublicationYear > 0)
                {
                    if (!string.IsNullOrEmpty(plainText)) plainText += "\n";
                    plainText += Localizer.Text("Year of publication:") + " " + book.PublicationYear;
                }

                // Show all series of the book, starting with the series being browsed
                if (book.Sequences != null && book.Sequences.Count > 0)
                {
                    var orderedSequences = book.Sequences
                        .OrderByDescending(s => s.Name == sequence)
                        .ToList();
                    foreach (var seq in orderedSequences)
                    {
                        if (!string.IsNullOrEmpty(plainText)) plainText += "\n";
                        plainText += Localizer.Text("Series:") + " " + seq.Name;
                        if (seq.NumberInSequence > 0)
                            plainText += " #" + seq.NumberInSequence;
                    }
                }

                entry.Add(
                    new XElement(Namespaces.dc + "language", book.Language),
                    new XElement(Namespaces.dc + "format", book.BookType == BookType.FB2 ? "fb2+zip" : "epub+zip"),
                    new XElement("content", new XAttribute("type", "text"), plainText),
                    new XElement("summary", new XAttribute("type", "text"), plainText),
                    new XElement("format", book.BookType == BookType.EPUB ? "epub" : "fb2"),
                    new XElement("size", string.Format("{0} Kb", (int)book.DocumentSize / 1024))
                );

                // Add cover and thumbnail links
                entry.Add(
                    new XElement("link", new XAttribute("href", book.CoverUrl),
                        new XAttribute("rel", "http://opds-spec.org/image"), new XAttribute("type", "image/jpeg")),
                    new XElement("link", new XAttribute("href", book.CoverUrl),
                        new XAttribute("rel", "x-stanza-cover-image"), new XAttribute("type", "image/jpeg")),
                    new XElement("link", new XAttribute("href", book.ThumbnailUrl),
                        new XAttribute("rel", "http://opds-spec.org/thumbnail"), new XAttribute("type", "image/jpeg")),
                    new XElement("link", new XAttribute("href", book.ThumbnailUrl),
                        new XAttribute("rel", "x-stanza-cover-image-thumbnail"), new XAttribute("type", "image/jpeg"))
                );

                // Add download links
                if (book.BookType == BookType.EPUB || (book.BookType == BookType.FB2 && !acceptFB2))
                {
                    entry.Add(new XElement("link",
                        new XAttribute("href", "/download/" + book.ID + "/epub"),
                        new XAttribute("rel", "http://opds-spec.org/acquisition/open-access"),
                        new XAttribute("type", "application/epub+zip")));
                }

                if (book.BookType == BookType.FB2)
                {
                    entry.Add(new XElement("link",
                        new XAttribute("href", "/download/" + book.ID + "/fb2"),
                        new XAttribute("rel", "http://opds-spec.org/acquisition/open-access"),
                        new XAttribute("type", "application/fb2+zip")));
                }

                // Add navigation links for all authors of this book
                foreach (string bookAuthor in book.Authors ?? new List<string>())
                {
                    entry.Add(new XElement("link",
                        new XAttribute("href", "/author-details/" + Uri.EscapeDataString(bookAuthor)),
                        new XAttribute("rel", "related"),
                        new XAttribute("type", "application/atom+xml;profile=opds-catalog"),
                        new XAttribute("title", string.Format(Localizer.Text("All books by author {0}"), bookAuthor))));
                }

                // Links to view all books in each series of the book (without author filter)
                var relatedSequences = book.Sequences != null && book.Sequences.Count > 0
                    ? book.Sequences.Select(s => s.Name).ToList()
                    : new List<string> { sequence };
                foreach (var seqName in relatedSequences.Distinct())
                {
                    entry.Add(new XElement("link",
                        new XAttribute("href", "/sequence/" + Uri.EscapeDataString(seqName)),
                        new XAttribute("rel", "related"),
                        new XAttribute("type", "application/atom+xml;profile=opds-catalog"),
                        new XAttribute("title", string.Format(Localizer.Text("All books by series {0}"), seqName))));
                }

                doc.Root.Add(entry);
            }

            return doc;
        }

    }
}