using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using Xunit;

namespace XenCenterLib.Tests
{
    public class ChangeableDictionaryTests
    {
        [Fact]
        public void PairRemovalRequiresMatchingValueAndNotifiesOnlyOnChange()
        {
            var cache = new ChangeableDictionary<string, int>();
            var changes = new List<CollectionChangeAction>();
            cache.CollectionChanged += (_, e) => changes.Add(e.Action);
            ICollection<KeyValuePair<string, int>> pairs = cache;
            var current = new KeyValuePair<string, int>("key", 2);
            pairs.Add(current);
            Assert.False(pairs.Remove(new KeyValuePair<string, int>("key", 1)));
            Assert.True(pairs.Contains(current));
            var copy = new KeyValuePair<string, int>[2];
            pairs.CopyTo(copy, 1);
            Assert.Equal(current, copy[1]);
            Assert.True(pairs.Remove(current));
            Assert.Equal(new[] { CollectionChangeAction.Add, CollectionChangeAction.Remove }, changes);
        }

        [Fact]
        public void NonGenericDictionarySupportsKeyLookupEnumerationAndCopy()
        {
            IDictionary cache = new ChangeableDictionary<string, int>();
            cache.Add("key", 1);
            cache["key"] = 2;
            cache.Remove(42);
            Assert.False(cache.Contains(42));
            Assert.Null(cache["missing"]);
            Assert.True(cache.Contains("key"));
            Assert.False(cache.IsFixedSize);
            Assert.False(cache.IsSynchronized);
            Assert.Same(cache.SyncRoot, cache.SyncRoot);
            var enumerator = cache.GetEnumerator();
            Assert.True(enumerator.MoveNext());
            var copy = new DictionaryEntry[1];
            cache.CopyTo(copy, 0);
            Assert.Equal(new DictionaryEntry("key", 2), copy[0]);
            Assert.Equal(copy[0], Assert.IsType<DictionaryEntry>(enumerator.Current));
        }
    }
}
