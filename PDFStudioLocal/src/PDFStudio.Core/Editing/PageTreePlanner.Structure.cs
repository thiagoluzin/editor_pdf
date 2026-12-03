using System.Globalization;

namespace PDFStudio.Core.Editing;

public static partial class PageTreePlanner
{
    private sealed class StructureCopies
    {
        private readonly BuildContext _context;
        private readonly SortedDictionary<int, string> _parents = [];
        private readonly string _rootValue;
        private readonly string _treeValue;
        private int _next;

        public StructureCopies(BuildContext context)
        {
            _context = context;
            _rootValue = EntryValue(context.Dictionary(context.CatalogNumber), "StructTreeRoot")
                ?? throw new InvalidDataException("A árvore de acessibilidade está ausente.");
            var root = Resolve(_rootValue);
            _treeValue = EntryValue(root, "ParentTree") ?? throw new InvalidDataException("Índice de tags ausente.");
            ReadNode(_treeValue, new HashSet<int>(), 0);
            var minimum = _parents.Count == 0 ? 0 : checked(_parents.Keys.Last() + 1);
            _next = Math.Max(minimum, int.TryParse(EntryValue(root, "ParentTreeNextKey"), out var next) ? next : 0);
        }

        public string CopyPage(string key, int page)
        {
            var value = Resolve(GetParent(key));
            var owners = ArrayValues(value, _context).ToArray();
            for (int mcid = 0; mcid < owners.Length; mcid++)
            {
                if (owners[mcid] == "null") continue;
                AddChild(owners[mcid], $"<< /Type /MCR /Pg {Reference(page)} /MCID {mcid} >>", 0);
            }
            return AddParent(value);
        }

        public string CopyAnnotation(string key, int page, int annotation, int original)
        {
            var owner = GetParent(key);
            AddChild(owner, $"<< /Type /OBJR /Pg {Reference(page)} /Obj {Reference(annotation)} >>", original);
            return AddParent(owner);
        }

        private void AddChild(string owner, string child, int original)
        {
            int number = ReferenceNumber(owner);
            var dictionary = _context.Dictionary(number);
            var value = EntryValue(dictionary, "K");
            var children = value is null ? [] : Resolve(value).StartsWith('[')
                ? ArrayValues(Resolve(value), _context).ToList() : new List<string> { value };
            if (_context.OriginalWidgets.TryGetValue(original, out int replacement))
            {
                for (int i = 0; i < children.Count; i++)
                {
                    var item = Resolve(children[i]);
                    if (!item.StartsWith("<<", StringComparison.Ordinal) || EntryValue(item, "Type") != "/OBJR" ||
                        EntryValue(item, "Obj") is not { } obj || ReferenceNumber(obj) != original) continue;
                    var changed = SetEntry(item, "/Obj", Reference(replacement));
                    if (children[i].EndsWith('R')) _context.Patches[ReferenceNumber(children[i])] = changed;
                    else children[i] = changed;
                }
            }
            children.Add(child);
            _context.Patches[number] = SetEntry(dictionary, "/K", "[ " + string.Join(' ', children) + " ]");
        }

        private string Resolve(string value) => value.EndsWith('R')
            ? _context.Patches.GetValueOrDefault(ReferenceNumber(value)) ?? _context.Reader.ObjectBodyOf(ReferenceNumber(value))
                ?? throw new InvalidDataException("Referência ausente na árvore de acessibilidade.")
            : value;

        private static int ReferenceNumber(string value) => PdfDictionaryText.ReadReference(value, 0).objNum;

        private void ReadNode(string value, HashSet<int> visited, int depth)
        {
            if (depth > 128 || value.EndsWith('R') && !visited.Add(ReferenceNumber(value)))
                throw new InvalidDataException("Há um ciclo no índice de tags.");
            var node = Resolve(value);
            if (EntryValue(node, "Kids") is { } kids)
                foreach (var child in ArrayValues(kids, _context)) ReadNode(child, visited, depth + 1);
            if (EntryValue(node, "Nums") is not { } nums) return;
            using var items = ArrayValues(nums, _context).GetEnumerator();
            while (items.MoveNext())
            {
                if (!int.TryParse(items.Current, NumberStyles.None, CultureInfo.InvariantCulture, out var key) ||
                    !items.MoveNext() || !_parents.TryAdd(key, items.Current))
                    throw new InvalidDataException("Chave inválida no índice de tags.");
            }
        }

        private string GetParent(string key) =>
            int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && _parents.TryGetValue(id, out var value)
                ? value : throw new InvalidDataException("A tag da página não existe no índice do documento.");

        private string AddParent(string value)
        {
            var key = _next;
            _next = checked(key + 1);
            _parents.Add(key, value);
            return key.ToString(CultureInfo.InvariantCulture);
        }

        public void WriteParentTree()
        {
            var tree = RemoveEntry(RemoveEntry(Resolve(_treeValue), "Kids"), "Limits");
            tree = SetEntry(tree, "/Nums", "[ " + string.Join(' ', _parents.Select(p =>
                FormattableString.Invariant($"{p.Key} {p.Value}"))) + " ]");
            var root = SetEntry(Resolve(_rootValue), "/ParentTreeNextKey", _next.ToString(CultureInfo.InvariantCulture));
            if (_treeValue.EndsWith('R')) _context.Patches[ReferenceNumber(_treeValue)] = tree;
            else root = SetEntry(root, "/ParentTree", tree);
            if (_rootValue.EndsWith('R')) _context.Patches[ReferenceNumber(_rootValue)] = root;
            else _context.Patches[_context.CatalogNumber] = SetEntry(_context.Dictionary(_context.CatalogNumber), "/StructTreeRoot", root);
        }
    }
}
