using RoslynRules.Exceptions;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace RoslynRules.Models
{
    /// <summary>
    /// The rules of a workflow, or the child rules of a rule. Keeps the links from each rule to its
    /// workflow and parent up to date, and tells the workflow when something changed.
    /// Every change creates a new array, so reading is safe while another thread edits the list.
    /// </summary>
    internal sealed class RuleList : IList<Rule>, IReadOnlyList<Rule>
    {
        private readonly object _lock = new();
        private readonly Workflow? _workflow;
        private readonly Rule? _parent;
        private volatile Rule[] _items = Array.Empty<Rule>();

        public RuleList(Workflow workflow) => _workflow = workflow;

        public RuleList(Rule parent) => _parent = parent;

        /// <summary>The rule these are the children of, or null for the top-level rules of a workflow.</summary>
        public Rule? Parent => _parent;

        /// <summary>The current rules. The returned array never changes.</summary>
        public Rule[] Items => _items;

        private Workflow? CurrentWorkflow => _workflow ?? _parent!.Workflow;

        public Rule this[int index]
        {
            get => _items[index];
            set
            {
                ArgumentNullException.ThrowIfNull(value);
                lock (_lock)
                {
                    var old = _items[index];
                    if (ReferenceEquals(old, value))
                        return;

                    Claim(value);
                    var items = (Rule[])_items.Clone();
                    items[index] = value;
                    _items = items;
                    Release(old);
                    Attach(value);
                }
                Changed();
            }
        }

        public int Count => _items.Length;

        public bool IsReadOnly => false;

        public void Add(Rule item) => Insert(null, item);

        public void Insert(int index, Rule item) => Insert((int?)index, item);

        private void Insert(int? index, Rule item)
        {
            ArgumentNullException.ThrowIfNull(item);
            lock (_lock)
            {
                var items = new List<Rule>(_items.Length + 1);
                items.AddRange(_items);
                if (index is { } at)
                    items.Insert(at, item);
                else
                    items.Add(item);

                Claim(item);
                _items = items.ToArray();
                Attach(item);
            }
            Changed();
        }

        public bool Remove(Rule item)
        {
            lock (_lock)
            {
                var index = Array.IndexOf(_items, item);
                if (index < 0)
                    return false;
                RemoveItem(index);
            }
            Changed();
            return true;
        }

        public void RemoveAt(int index)
        {
            lock (_lock)
            {
                RemoveItem(index);
            }
            Changed();
        }

        private void RemoveItem(int index)
        {
            var items = new List<Rule>(_items);
            var item = items[index];
            items.RemoveAt(index);
            _items = items.ToArray();
            Release(item);
        }

        public void Clear() => ReplaceWith(null);

        /// <summary>Replaces all rules. Rules that are already in this list may be part of the new ones.</summary>
        public void ReplaceWith(IEnumerable<Rule>? rules)
        {
            var items = rules?.ToArray() ?? Array.Empty<Rule>();
            if (items.Contains(null!))
                throw new ArgumentException("A list of rules cannot contain null.", nameof(rules));

            lock (_lock)
            {
                var old = _items;
                var added = new List<Rule>();
                try
                {
                    foreach (var rule in items.Except(old))
                    {
                        Claim(rule);
                        added.Add(rule);
                    }
                    foreach (var duplicate in items.GroupBy(r => r).Where(g => g.Count() > 1))
                        Claim(duplicate.Key); // always fails: it is in this list already
                }
                catch
                {
                    // Leave everything as it was.
                    foreach (var rule in added)
                        rule.Owner = null;
                    throw;
                }

                _items = items;
                foreach (var rule in added)
                    Attach(rule);
                foreach (var rule in old.Except(items))
                    Release(rule);
            }
            Changed();
        }

        private void Claim(Rule rule)
        {
            for (var ancestor = _parent; ancestor is not null; ancestor = ancestor.ParentRule)
            {
                if (ReferenceEquals(ancestor, rule))
                    throw new CircularReferenceException(rule.Id, rule.Description);
            }

            if (rule.TryClaim(this))
                return;

            var owner = rule.Owner;
            var place = owner?._parent is { } parent
                ? $"is already a child of rule '{parent.Description}' (Id: {parent.Id})"
                : $"already belongs to workflow '{owner?._workflow?.Description}' (Id: {owner?._workflow?.Id})";
            throw new InvalidOperationException(
                $"Rule '{rule.Description}' (Id: {rule.Id}) {place}. A rule can only be in one place; remove it there first.");
        }

        private void Attach(Rule rule) => rule.SetWorkflow(CurrentWorkflow);

        private static void Release(Rule rule)
        {
            // In this order: once the rule has no owner, another list can claim it and set its workflow.
            rule.SetWorkflow(null);
            rule.Owner = null;
        }

        private void Changed() => CurrentWorkflow?.MarkChanged();

        public bool Contains(Rule item) => Array.IndexOf(_items, item) >= 0;

        public int IndexOf(Rule item) => Array.IndexOf(_items, item);

        public void CopyTo(Rule[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

        public IEnumerator<Rule> GetEnumerator() => ((IEnumerable<Rule>)_items).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
