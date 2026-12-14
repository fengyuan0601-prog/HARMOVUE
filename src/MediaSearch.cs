// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using ToolGood.Words.Pinyin;

namespace LocalMedia;

// Immutable UI snapshots keep background indexing away from mutable library objects.
internal sealed record SearchDocument(string Id, string Text, string FileName = "")
{
    public static SearchDocument From(Media media) => new(media.Id,
        string.Join('\n', media.Title, media.Artist, media.AlbumArtist, media.Album, media.Category, Path.GetFileNameWithoutExtension(media.Path)), Path.GetFileName(media.Path));
}

internal sealed class MediaSearch
{
    struct Entry(string text, string name)
    {
        public readonly string Text = text, Name = name;
        public string? Full, Initials;
    }
    readonly record struct Term(string Literal, string Compact, bool Roman)
    {
        public static Term From(string word)
        {
            string literal = Normalize(word), compact = Simplify(word);
            return new(literal, compact, compact.Length > 0 && compact.All(char.IsAsciiLetterOrDigit)
                && literal.All(c => char.IsAsciiLetterOrDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark
                    || char.IsLetter(c) && c is >= '\u00c0' and <= '\u024f'));
        }

        public bool Matches(in Entry e) => e.Text.Contains(Literal, StringComparison.Ordinal)
            || Literal.Contains('.') && e.Name.Contains(Literal, StringComparison.Ordinal)
            || Roman && (e.Full!.Contains(Compact, StringComparison.Ordinal) || e.Initials!.Contains(Compact, StringComparison.Ordinal));
    }

    readonly Dictionary<string, (string Full, string Initials)> syllables = [];
    readonly SemaphoreSlim serial = new(1);
    SearchDocument[]? snapshot;
    Entry[] rows = [];
    Task<Postings?>? build;
    int revision;
    Postings? Index => build is { IsCompletedSuccessfully: true } done ? done.Result : null;
    bool ready, phonetic;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static string Normalize(string value, NormalizationForm form = NormalizationForm.FormKC)
    {
        if (Ascii.IsValid(value)) return value.ToLowerInvariant();
        // ASCII and unified Han characters have no compatibility forms.
        bool simple = true, upper = false;
        foreach (char c in value)
        {
            if (char.IsAscii(c)) upper |= char.IsAsciiLetterUpper(c);
            else if (c is < '\u4e00' or > '\u9fff') { simple = false; break; }
        }
        if (simple) return upper ? value.ToLowerInvariant() : value;
        try { return value.Normalize(form).ToLowerInvariant(); }
        catch (ArgumentException)
        {
            // Replace invalid UTF-16 in this search copy only, not in the tag.
            string safe = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(value)).Replace('\ufffe', '\ufffd').Replace('\uffff', '\ufffd');
            return safe.Normalize(form).ToLowerInvariant();
        }
    }

    static string Simplify(string value)
    {
        var output = new StringBuilder(value.Length);
        foreach (char c in Normalize(value, NormalizationForm.FormKD))
            if (char.IsLetterOrDigit(c)) output.Append(c);
        return output.ToString();
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    (string Full, string Initials) Aliases(string value, StringBuilder full, StringBuilder initials)
    {
        // Album/artist names and Chinese path segments recur across a library.
        // Transliterate each contiguous Han phrase once; ASCII/numeric parts
        // need no dictionary work. Preserve phrase-level polyphonic handling.
        full.Clear(); initials.Clear();
        var phrases = syllables.GetAlternateLookup<ReadOnlySpan<char>>();
        static bool Han(char c) => c is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';
        for (int i = 0; i < value.Length;)
        {
            int start = i; bool chinese = Han(value[i]);
            while (i < value.Length && Han(value[i]) == chinese) i++;
            var part = value.AsSpan(start, i - start);
            if (!chinese)
            {
                // Preserve field separators to prevent matches across metadata fields.
                if (!Ascii.IsValid(part)) part = Normalize(part.ToString(), NormalizationForm.FormKD);
                foreach (char c in part)
                    if (char.IsLetterOrDigit(c) || c == '\n')
                    {
                        char lower = char.ToLowerInvariant(c);
                        full.Append(lower); initials.Append(lower);
                    }
                continue;
            }
            if (!phrases.TryGetValue(part, out var alias))
            {
                string phrase = part.ToString();
                alias = (Simplify(WordsHelper.GetPinyin(phrase)), Simplify(WordsHelper.GetFirstPinyin(phrase)));
                if (syllables.Count >= 8192) syllables.Clear();
                syllables[phrase] = alias;
            }
            full.Append(alias.Full); initials.Append(alias.Initials);
        }
        return (full.ToString(), initials.ToString());
    }

    public async Task<HashSet<string>> FindAsync(SearchDocument[] documents, string query, CancellationToken cancel)
    {
        await serial.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Term.From).ToArray();
            bool roman = terms.Any(t => t.Roman);
            if (ready && (!roman || phonetic) && ReferenceEquals(snapshot, documents)
                && query.Length <= 256 && Index?.Candidates(terms) is ICollection<int> { Count: <= 256 } small)
                return Match(documents, terms, small, cancel);
            return await Task.Run(() => Find(documents, terms, roman, cancel), cancel).ConfigureAwait(false);
        }
        finally { serial.Release(); }
    }

    HashSet<string> Find(SearchDocument[] documents, Term[] terms, bool roman, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!ReferenceEquals(snapshot, documents))
        {
            var next = new Entry[documents.Length];
            if (snapshot != null)
                for (int i = 0; i < Math.Min(rows.Length, documents.Length); i++)
                    if (snapshot[i] == documents[i]) next[i] = rows[i];
            rows = next;
            snapshot = documents;
            Interlocked.Increment(ref revision);
            build = null;
            ready = phonetic = false;
        }
        if (!ready || roman && !phonetic)
        {
            // Publish only a complete index. Interrupted passes can reuse individual rows.
            var data = rows;
            var full = new StringBuilder(); var initials = new StringBuilder();
            for (int i = 0; i < rows.Length; i++)
            {
                cancel.ThrowIfCancellationRequested();
                ref var row = ref rows[i];
                if (row.Text == null) row = new(Normalize(documents[i].Text), Normalize(documents[i].FileName));
                if (roman && row.Full == null) (row.Full, row.Initials) = Aliases(documents[i].Text, full, initials);
            }
            // Answer the first query directly. The text index reads only
            // immutable fields while a later query fills in aliases. Each
            // worker owns its buckets; a superseding snapshot retires it.
            int version = Interlocked.Increment(ref revision);
            build = data.Length < 1024 ? null : Task.Run(() =>
            {
                var next = new Postings(data.Length);
                for (int i = 0; i < data.Length; i++)
                {
                    if ((i & 255) == 0 && version != Volatile.Read(ref revision)) return null;
                    next.Add(i, data[i], roman);
                }
                return next;
            });
            ready = true;
            phonetic = roman;
        }

        return Match(documents, terms, Index?.Candidates(terms) ?? Enumerable.Range(0, rows.Length), cancel);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    HashSet<string> Match(SearchDocument[] documents, Term[] terms, IEnumerable<int> candidates, CancellationToken cancel)
    {
        HashSet<string> found = [];
        foreach (int i in candidates)
        {
            cancel.ThrowIfCancellationRequested();
            bool match = true;
            foreach (var term in terms)
                if (!term.Matches(rows[i])) { match = false; break; }
            if (match) found.Add(documents[i].Id);
        }
        return found;
    }

    // A bit per block of rows for each hashed substring. An intersection
    // rejects whole blocks. Collisions only increase the exact-match work.
    // Bound the table at 16 words per key (8 MiB), independent of library size.
    sealed class Postings(int count)
    {
        readonly int block = Math.Max(16, (count - 1) / 1024 + 1);
        readonly int stride = Math.Min(16, (count - 1) / 1024 + 1);
        readonly ulong[] bits = new ulong[65536 * Math.Min(16, (count - 1) / 1024 + 1)];

        int Key(string text, int i, int length)
        {
            uint pair = ((uint)text[i] << 16) | text[i + 1];
            if (length == 4) pair = unchecked(pair * 0x85EBCA77U) ^ (((uint)text[i + 2] << 16) | text[i + 3]);
            return (int)(unchecked(pair * 0x9E3779B1U) >> 16) * stride;
        }

        public void Add(int i, in Entry row, bool roman)
        {
            int group = i / block;
            AddText(group, row.Text);
            AddText(group, row.Name);
            if (roman) { AddText(group, row.Full!); AddText(group, row.Initials!); }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void AddText(int group, string text)
        {
            int word = group >> 6;
            ulong mask = 1UL << group;
            for (int i = 0; i < text.Length - 1; i++)
            {
                bits[Key(text, i, 2) + word] |= mask;
                if (i < text.Length - 3) bits[Key(text, i, 4) + word] |= mask;
            }
        }

        public IEnumerable<int> Candidates(Term[] terms)
        {
            Span<ulong> keep = stackalloc ulong[stride];
            keep.Fill(ulong.MaxValue);
            foreach (var term in terms)
            {
                string text = term.Literal;
                if (term.Roman && text != term.Compact) continue;
                int len = text.Length >= 4 ? 4 : 2;
                for (int i = 0; i <= text.Length - len; i++)
                {
                    int offset = Key(text, i, len);
                    for (int j = 0; j < stride; j++) keep[j] &= bits[offset + j];
                }
            }
            int size = 0;
            foreach (ulong word in keep) size += System.Numerics.BitOperations.PopCount(word);
            if (size == 0) return Array.Empty<int>();
            if ((long)size * block >= count / 2) return Enumerable.Range(0, count);
            List<int> matches = new(size * block);
            for (int i = 0; i < stride; i++)
                for (ulong mask = keep[i]; mask != 0; mask &= mask - 1)
                {
                    int start = (i * 64 + System.Numerics.BitOperations.TrailingZeroCount(mask)) * block;
                    for (int j = start; j < Math.Min(count, start + block); j++) matches.Add(j);
                }
            return matches;
        }
    }
}
