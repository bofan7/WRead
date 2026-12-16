using System;
using System.Collections.Generic;

namespace WRead {
    // Store one cumulative count per page. Even a one-letter search only materializes
    // the visible rows and one page of offsets, while F3 can reach every match.
    public sealed class SearchIndex {
        readonly Book book;
        readonly string query;
        readonly int[] first, carry;
        readonly List<SearchHit> cache = new List<SearchHit>();
        int cachedPage = -1;
        public int Count { get; private set; }
        public SearchIndex() { }
        public SearchIndex(Book source, string term) {
            book = source;
            query = term;
            first = new int[book.Count + 1];
            carry = new int[book.Count + 1];
            if (string.IsNullOrEmpty(term)) return;
            for (int n = 0; n < book.Count; n++) {
                int remaining;
                Count += Scan(n, null, out remaining);
                first[n + 1] = Count;
                carry[n + 1] = remaining;
            }
        }
        int Scan(int n, List<SearchHit> output, out int remaining) {
            var leaf = book.Pages[n];
            int count = 0;
            if (leaf.StartsChapter) {
                for (int i = 0; (i = leaf.Heading.IndexOf(query, i, StringComparison.OrdinalIgnoreCase)) >= 0; i += query.Length) {
                    if (output != null) output.Add(new SearchHit { Page = n, InHeading = true, Start = i });
                    count++;
                }
            }
            string text = book.SearchBody(n, query.Length - 1);
            int start = carry[n];
            while (start < leaf.Body.Length) {
                int i = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
                if (i < 0 || i >= leaf.Body.Length) break;
                if (output != null) output.Add(new SearchHit { Page = n, Start = i });
                start = i + query.Length;
                count++;
            }
            remaining = Math.Max(0, start - leaf.Body.Length - leaf.Gap.Length);
            return count;
        }
        public int FirstOnPage(int page) { return Count == 0 ? 0 : first[page]; }
        public int Continuation(int page) { return Count == 0 ? 0 : carry[page]; }
        public SearchHit this[int index] {
            get {
                if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException("index");
                if (cachedPage < 0 || index < first[cachedPage] || index >= first[cachedPage + 1]) {
                    int low = 0, high = book.Count;
                    while (low < high) {
                        int mid = (low + high) / 2;
                        if (first[mid + 1] <= index) low = mid + 1; else high = mid;
                    }
                    cachedPage = low;
                    cache.Clear();
                    int unused;
                    Scan(low, cache, out unused);
                }
                return cache[index - first[cachedPage]];
            }
        }
        public List<SearchHit> First(int limit) {
            var rows = new List<SearchHit>();
            for (int i = 0; i < Count && i < limit; i++) rows.Add(this[i]);
            return rows;
        }
    }
}
