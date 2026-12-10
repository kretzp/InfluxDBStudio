using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CymaticLabs.InfluxDB.Data
{
    public enum QueryLanguage { InfluxQL, Flux, Sql }
    public enum QueryValueKind { Null, String, Boolean, Int64, UInt64, Decimal, Float64, BigInteger, Timestamp, Json, Mixed }

    public sealed class QueryRequest
    {
        public string Resource { get; private set; }
        public string Text { get; private set; }
        public QueryLanguage Language { get; private set; }
        public int PreviewRowLimit { get; private set; }
        public TimeSpan Timeout { get; private set; }
        public long MaxCacheBytes { get; private set; }
        public int MaxTables { get; private set; }
        internal string CacheRootDirectory { get; set; }
        public QueryRequest(string resource, string text, QueryLanguage language = QueryLanguage.InfluxQL,
            int previewRowLimit = 1000, TimeSpan? timeout = null, long maxCacheBytes = 256L * 1024 * 1024, int maxTables = 100)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Enter a query.", "text");
            if (!Enum.IsDefined(typeof(QueryLanguage), language)) throw new ArgumentOutOfRangeException("language");
            if (previewRowLimit < 0 || previewRowLimit > 100000) throw new ArgumentOutOfRangeException("previewRowLimit");
            if (maxCacheBytes < 1 || maxTables < 1 || maxTables > 1000) throw new ArgumentOutOfRangeException("maxCacheBytes");
            var duration = timeout ?? TimeSpan.FromSeconds(30);
            if (duration <= TimeSpan.Zero || duration > TimeSpan.FromHours(1)) throw new ArgumentOutOfRangeException("timeout");
            Resource = resource; Text = text; Language = language; PreviewRowLimit = previewRowLimit;
            Timeout = duration; MaxCacheBytes = maxCacheBytes; MaxTables = maxTables;
        }
        public static InfluxCapability Capability(QueryLanguage language)
        {
            switch (language)
            {
                case QueryLanguage.InfluxQL: return InfluxCapability.QueryInfluxQL;
                case QueryLanguage.Flux: return InfluxCapability.QueryFlux;
                case QueryLanguage.Sql: return InfluxCapability.QuerySql;
                default: return InfluxCapability.Unknown;
            }
        }
    }

    public sealed class QueryTimestamp
    {
        public string UtcText { get; private set; }
        private readonly DateTimeOffset second;
        private readonly string fraction;
        private QueryTimestamp(DateTimeOffset second, string fraction)
        {
            this.second = second.ToUniversalTime(); this.fraction = fraction;
            UtcText = this.second.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + (fraction.Length == 0 ? "" : "." + fraction) + "Z";
        }
        public static bool TryParse(string text, out QueryTimestamp value)
        {
            value = null;
            if (text == null) return false;
            var match = Regex.Match(text, @"^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2})(?:\.(\d{1,9}))?(Z|[+-]\d{2}:\d{2})$");
            DateTimeOffset date;
            if (!match.Success || !DateTimeOffset.TryParse(match.Groups[1].Value + match.Groups[3].Value,
                CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return false;
            value = new QueryTimestamp(date, match.Groups[2].Value); return true;
        }
        public string FormatDisplay(string dateFormat, string timeFormat)
        {
            try
            {
                if (fraction.Length > 0) timeFormat = timeFormat.Replace("ss", "ss'." + fraction + "'");
                return second.ToString(dateFormat, CultureInfo.InvariantCulture) + " " + second.ToString(timeFormat, CultureInfo.InvariantCulture) + " UTC";
            }
            catch (FormatException) { return UtcText; }
        }
        public override string ToString() { return UtcText; }
    }

    public sealed class QueryValue
    {
        public QueryValueKind Kind { get; private set; }
        public object Value { get; private set; }
        private QueryValue(QueryValueKind kind, object value) { Kind = kind; Value = value; }
        public static QueryValue From(object value)
        {
            var token = value as JValue;
            if (token != null) value = token.Value;
            if (value == null) return new QueryValue(QueryValueKind.Null, null);
            if (value is QueryValue) return (QueryValue)value;
            if (value is QueryTimestamp) return new QueryValue(QueryValueKind.Timestamp, value);
            if (value is bool) return new QueryValue(QueryValueKind.Boolean, value);
            if (value is ulong) return new QueryValue(QueryValueKind.UInt64, value);
            if (value is BigInteger)
            {
                var number = (BigInteger)value;
                if (number >= long.MinValue && number <= long.MaxValue) return From((long)number);
                if (number >= ulong.MinValue && number <= ulong.MaxValue) return From((ulong)number);
                return new QueryValue(QueryValueKind.BigInteger, value);
            }
            if (value is long || value is int || value is uint || value is short || value is ushort || value is byte || value is sbyte)
                return new QueryValue(QueryValueKind.Int64, Convert.ToInt64(value, CultureInfo.InvariantCulture));
            if (value is decimal) return new QueryValue(QueryValueKind.Decimal, value);
            if (value is double || value is float) return new QueryValue(QueryValueKind.Float64, Convert.ToDouble(value, CultureInfo.InvariantCulture));
            if (value is DateTimeOffset || value is DateTime && ((DateTime)value).Kind != DateTimeKind.Unspecified)
            {
                var date = value is DateTimeOffset ? ((DateTimeOffset)value).ToUniversalTime() : new DateTimeOffset(((DateTime)value).ToUniversalTime());
                QueryTimestamp timestamp;
                QueryTimestamp.TryParse(date.ToString("o", CultureInfo.InvariantCulture), out timestamp);
                return new QueryValue(QueryValueKind.Timestamp, timestamp);
            }
            if (value is JToken) return new QueryValue(QueryValueKind.Json, ((JToken)value).DeepClone());
            return new QueryValue(QueryValueKind.String, Convert.ToString(value, CultureInfo.InvariantCulture));
        }
        internal QueryValue AsTimestamp()
        {
            QueryTimestamp timestamp;
            return Kind == QueryValueKind.String && QueryTimestamp.TryParse((string)Value, out timestamp) ? From(timestamp) : this;
        }
        public string Format()
        {
            if (Value == null) return "";
            if (Kind == QueryValueKind.Float64) return ((double)Value).ToString("R", CultureInfo.InvariantCulture);
            if (Kind == QueryValueKind.Json) return ((JToken)Value).ToString(Formatting.None);
            return Convert.ToString(Value, CultureInfo.InvariantCulture);
        }
        internal JArray CacheCell() { return new JArray((int)Kind, Kind == QueryValueKind.Null ? null : Format()); }
        internal static QueryValue FromCache(JArray cell)
        {
            var kind = (QueryValueKind)(int)cell[0]; var text = (string)cell[1];
            switch (kind)
            {
                case QueryValueKind.Null: return From(null);
                case QueryValueKind.Boolean: return From(bool.Parse(text));
                case QueryValueKind.Int64: return From(long.Parse(text, CultureInfo.InvariantCulture));
                case QueryValueKind.UInt64: return From(ulong.Parse(text, CultureInfo.InvariantCulture));
                case QueryValueKind.Decimal: return From(decimal.Parse(text, CultureInfo.InvariantCulture));
                case QueryValueKind.Float64: return From(double.Parse(text, CultureInfo.InvariantCulture));
                case QueryValueKind.BigInteger: return From(BigInteger.Parse(text, CultureInfo.InvariantCulture));
                case QueryValueKind.Timestamp:
                    QueryTimestamp stamp;
                    if (!QueryTimestamp.TryParse(text, out stamp)) throw new System.IO.InvalidDataException("Invalid cached timestamp.");
                    return From(stamp);
                case QueryValueKind.Json: return From(new JRaw(text));
                default: return From(text);
            }
        }
        internal void WriteJson(JsonWriter writer)
        {
            if (Kind == QueryValueKind.Null) writer.WriteNull();
            else if (Kind == QueryValueKind.Timestamp) writer.WriteValue(Format());
            else if (Kind == QueryValueKind.BigInteger) writer.WriteRawValue(Format());
            else if (Kind == QueryValueKind.Json) ((JToken)Value).WriteTo(writer);
            else writer.WriteValue(Value);
        }
    }

    public sealed class QueryColumn
    {
        public string SourceType { get; internal set; }
        public string Name { get; internal set; }
        public string ExportName { get; internal set; }
        public QueryValueKind Kind { get; internal set; }
    }
}
