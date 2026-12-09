using System.Linq.Expressions;
using soft.square.net.WebApi.Contracts.Lookups;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Lookups;

/// <summary>
/// Records what a module declares, because the host's lookup engine is internal. <see cref="Search{T}"/> composes the
/// declared source the way the engine does: search on the text, the declared order, one page, then the key, the text
/// and the columns.
/// </summary>
public sealed class RecordingLookupBuilder : ILookupBuilder
{
    public Dictionary<string, object> Lookups { get; } = [];

    public ILookupDefinitionBuilder<T> For<T>(string name) where T : class
    {
        var lookup = new Recorded<T>();
        Lookups.Add(name, lookup);
        return lookup;
    }

    public Recorded<T> Get<T>(string name) where T : class => (Recorded<T>)Lookups[name];

    public sealed class Recorded<T> : ILookupDefinitionBuilder<T> where T : class
    {
        public LambdaExpression? KeyExpression { get; private set; }
        public Expression<Func<T, string>>? TextExpression { get; private set; }
        public LambdaExpression? OrderExpression { get; private set; }
        public bool OrderDescending { get; private set; }
        public string[] SearchFields { get; private set; } = [];
        public string[] ColumnFields { get; private set; } = [];
        public string? PermissionName { get; private set; }
        public List<string> FilterFields { get; } = [];
        public string? LabelText { get; private set; }
        public Func<IServiceProvider, IQueryable<T>>? SourceFactory { get; private set; }

        public ILookupDefinitionBuilder<T> Key<TKey>(Expression<Func<T, TKey>> key) { KeyExpression = key; return this; }
        public ILookupDefinitionBuilder<T> Text(Expression<Func<T, string>> text) { TextExpression = text; return this; }
        public ILookupDefinitionBuilder<T> Text(string culture, Expression<Func<T, string>> text) => this;
        public ILookupDefinitionBuilder<T> TextField(string property) => this;
        public ILookupDefinitionBuilder<T> Render(Func<LookupItem, string> render) => this;
        public ILookupDefinitionBuilder<T> SearchOn(params string[] properties) { SearchFields = properties; return this; }
        public ILookupDefinitionBuilder<T> Where(Expression<Func<T, bool>> predicate) => throw new NotSupportedException();
        public ILookupDefinitionBuilder<T> OrderBy<TValue>(Expression<Func<T, TValue>> order, bool descending = false)
        {
            (OrderExpression, OrderDescending) = (order, descending);
            return this;
        }
        public ILookupDefinitionBuilder<T> ParentField(string property) => throw new NotSupportedException();
        public ILookupDefinitionBuilder<T> Hierarchy(string parentProperty, string? leafProperty = null) => throw new NotSupportedException();
        public ILookupDefinitionBuilder<T> FilterOn(string property, string? label = null, string? valueLookup = null) { FilterFields.Add(property); return this; }
        public ILookupDefinitionBuilder<T> Columns(params string[] properties) { ColumnFields = properties; return this; }
        public ILookupDefinitionBuilder<T> Permission(string permission) { PermissionName = permission; return this; }
        public ILookupDefinitionBuilder<T> Label(string label, string? description = null) { LabelText = label; return this; }
        public ILookupDefinitionBuilder<T> FieldLabel(string property, string culture, string label) => this;
        public ILookupDefinitionBuilder<T> ColumnDisplay(string property, string display) => this;
        public ILookupDefinitionBuilder<T> Source(Func<IServiceProvider, IQueryable<T>> source) { SourceFactory = source; return this; }

        /// <summary>One page of the source: text containing <paramref name="q"/> (every search field), in the declared order.</summary>
        public List<T> Search(IServiceProvider services, string? q = null, int take = 20)
        {
            var query = SourceFactory!(services);
            if (!string.IsNullOrEmpty(q))
            {
                var row = Expression.Parameter(typeof(T), "r");
                var contains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
                var any = SearchFields
                    .Select(f => (Expression)Expression.Call(Expression.Property(row, f), contains, Expression.Constant(q)))
                    .Aggregate(Expression.OrElse);
                query = query.Where(Expression.Lambda<Func<T, bool>>(any, row));
            }
            if (OrderExpression is not null)
            {
                var method = OrderDescending ? nameof(Queryable.OrderByDescending) : nameof(Queryable.OrderBy);
                query = query.Provider.CreateQuery<T>(Expression.Call(typeof(Queryable), method,
                    [typeof(T), OrderExpression.ReturnType], query.Expression, Expression.Quote(OrderExpression)));
            }
            return query.Take(take).ToList();
        }

        /// <summary>Resolving saved keys: the rows whose key is one of <paramref name="keys"/> (parsed to the key's type; unparsable keys match nothing).</summary>
        public List<T> Resolve(IServiceProvider services, params string[] keys)
        {
            var row = KeyExpression!.Parameters[0];
            var keyType = KeyExpression.ReturnType;
            var parsed = Array.CreateInstance(keyType, keys.Length);
            var count = 0;
            foreach (var key in keys)
            {
                try { parsed.SetValue(Convert.ChangeType(key, keyType, System.Globalization.CultureInfo.InvariantCulture), count++); }
                catch (FormatException) { }
            }
            var values = Array.CreateInstance(keyType, count);
            Array.Copy(parsed, values, count);
            return SourceFactory!(services).Where(Expression.Lambda<Func<T, bool>>(
                Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [keyType], Expression.Constant(values), KeyExpression.Body), row)).ToList();
        }
    }
}
