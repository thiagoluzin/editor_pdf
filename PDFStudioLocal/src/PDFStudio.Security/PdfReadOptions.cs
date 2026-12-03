using UglyToad.PdfPig;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Security;

public static class PdfReadOptions
{
    public const int DefaultStreamLimit = 256 * 1024 * 1024;
    private static readonly IFilterProvider DefaultFilters = new LimitedFilters(DefaultStreamLimit);

    public static ParsingOptions Create(string? password = null, int maximumStreamBytes = DefaultStreamLimit) =>
        new() { Password = password ?? "", FilterProvider = Filters(maximumStreamBytes) };

    internal static int DocumentLimit(PdfDocument document, int requested) =>
        document.Structure.FilterProvider.GetNamedFilters([NameToken.FlateDecode])[0] is LimitedFilter filter
            ? Math.Min(requested, filter.Limit) : requested;

    internal static IFilterProvider Filters(int maximumStreamBytes) =>
        maximumStreamBytes == DefaultStreamLimit ? DefaultFilters : new LimitedFilters(maximumStreamBytes);

    private sealed class LimitedFilters : IFilterProvider
    {
        private readonly Dictionary<IFilter, IFilter> _filters;

        internal LimitedFilters(int limit)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(limit);
            _filters = DefaultFilterProvider.Instance.GetAllFilters().ToDictionary(f => f, f => f.IsSupported ? new LimitedFilter(f, limit) : f);
        }

        public IReadOnlyList<IFilter> GetFilters(DictionaryToken dictionary) =>
            Select(DefaultFilterProvider.Instance.GetFilters(dictionary));
        public IReadOnlyList<IFilter> GetNamedFilters(IReadOnlyList<NameToken> names) =>
            Select(DefaultFilterProvider.Instance.GetNamedFilters(names));
        public IReadOnlyList<IFilter> GetAllFilters() => _filters.Values.ToArray();
        private IFilter[] Select(IReadOnlyList<IFilter> filters) => filters.Select(f => _filters[f]).ToArray();
    }

    private sealed class LimitedFilter(IFilter original, int limit) : IFilter
    {
        public bool IsSupported => original.IsSupported;
        internal int Limit => limit;

        public Memory<byte> Decode(Memory<byte> input, DictionaryToken dictionary, IFilterProvider provider, int index)
        {
            var parameters = DecodeParameterResolver.GetFilterParameters(dictionary, index);
            switch (original)
            {
                case FlateFilter:
                    return PdfPredictor.Restore(LimitedPdfDecoder.Inflate(input, limit), parameters);
                case LzwFilter:
                    return PdfPredictor.Restore(LimitedPdfDecoder.Lzw(input.Span, limit,
                        Integer(parameters, "EarlyChange", 1)), parameters);
                case RunLengthFilter:
                    return LimitedPdfDecoder.RunLength(input.Span, limit);
                case Ascii85Filter:
                    return LimitedPdfDecoder.Ascii85(input.Span, limit);
                case AsciiHexDecodeFilter:
                    return LimitedPdfDecoder.AsciiHex(input.Span, limit);
                case CcittFaxDecodeFilter:
                    int columns = Integer(parameters, "Columns", 1728);
                    int height = Integer(dictionary, "Height", Integer(dictionary, "H", 0));
                    int rows = height > 0 ? height : Integer(parameters, "Rows", 0);
                    if (columns <= 0 || rows < 0) throw new InvalidDataException("Dimensões de fax inválidas.");
                    // The fax decoder also keeps change positions for a scan line as integers.
                    LimitedPdfDecoder.CheckSize(((long)columns + 2) * sizeof(int), limit);
                    LimitedPdfDecoder.CheckSize(((columns + 7L) / 8) * rows, limit);
                    break;
            }
            var result = original.Decode(input, dictionary, provider, index);
            LimitedPdfDecoder.CheckSize(result.Length, limit);
            return result;
        }
    }

    internal static int Integer(DictionaryToken dictionary, string key, int fallback) =>
        dictionary.TryGet(NameToken.Create(key), out IToken token) && token is NumericToken value ? checked((int)value.Double) : fallback;
}
