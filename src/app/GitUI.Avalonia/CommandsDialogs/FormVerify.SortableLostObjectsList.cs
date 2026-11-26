namespace GitUI.CommandsDialogs;

partial class FormVerify
{
    // Avalonia's explicitly refreshed rows use the same comparers without a WinForms binding list.
    private sealed class SortableLostObjectsList : List<LostObject>
    {
        private static readonly Dictionary<string, Comparison<LostObject>> _comparisons;

        static SortableLostObjectsList()
        {
            _comparisons = new(StringComparer.Ordinal)
            {
                [nameof(LostObject.RawType)] = (x, y) => string.Compare(x.RawType, y.RawType, StringComparison.Ordinal),
                [nameof(LostObject.ObjectId)] = (x, y) => x.ObjectId.CompareTo(y.ObjectId),
                [nameof(LostObject.Author)] = (x, y) => string.Compare(x.Author, y.Author, StringComparison.CurrentCulture),
                [nameof(LostObject.Date)] = (x, y) => x.Date.HasValue && y.Date.HasValue
                    ? DateTime.Compare(x.Date.Value, y.Date.Value)
                    : Comparer<bool>.Default.Compare(x.Date.HasValue, y.Date.HasValue),
                [nameof(LostObject.Subject)] = (x, y) => string.Compare(x.Subject, y.Subject, StringComparison.CurrentCulture),
                [nameof(LostObject.Parent)] = (x, y) => x.Parent.CompareTo(y.Parent),
            };
        }

        public void SortBy(string column, bool ascending)
        {
            Comparison<LostObject> comparison = _comparisons[column];
            Sort(ascending ? comparison : (x, y) => comparison(y, x));
        }
    }
}
