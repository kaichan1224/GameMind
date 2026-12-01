using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace GameMind.ApiDocs
{
    /// <summary>
    /// GameMind.dll の公開 API を、XML ドキュメントコメントと合わせて名前空間ごとの Markdown（docs/api/）に書き出す。
    /// 使い方: dotnet run --project GameMind.ApiDocs -c Release -- ../docs/api
    /// </summary>
    internal static class Program
    {
        private static Dictionary<string, XElement> docs;

        private static int Main(string[] args)
        {
            string outDir = args.Length > 0 ? args[0] : "../docs/api";
            var asm = typeof(GameMind.IRng).Assembly;
            string xmlPath = Path.ChangeExtension(asm.Location, ".xml");
            if (!File.Exists(xmlPath))
            {
                Console.Error.WriteLine("XML documentation not found: " + xmlPath);
                return 1;
            }
            docs = XDocument.Load(xmlPath).Descendants("member")
                .GroupBy(m => (string)m.Attribute("name")).ToDictionary(g => g.Key, g => g.First());
            Directory.CreateDirectory(outDir);
            var types = asm.GetExportedTypes().Where(t => !t.IsNested || t.DeclaringType.IsPublic).OrderBy(t => t.Namespace).ThenBy(t => Name(t)).ToList();
            var index = new StringBuilder();
            index.Append("# GameMind API reference\n\n");
            index.Append("`dotnet/GameMind.ApiDocs` が `GameMind.dll`（netstandard2.1）の公開型と XML ドキュメントコメントから生成する。手で編集しないこと。\n");
            index.Append("再生成: `cd dotnet && dotnet build GameMind.sln -c Release && dotnet run --project GameMind.ApiDocs -c Release -- ../docs/api`\n\n");
            index.Append("Unity 専用の型（`GameMind.Unity`：GameMindSettings・GameMindRunner・GameMindModelAsset・GameMindRecorder・GmmImporter）は [導入ガイド](../guide/README.md#unity-api) を参照。\n\n");
            foreach (var ns in types.GroupBy(t => t.Namespace))
            {
                string file = ns.Key + ".md";
                index.Append("## [").Append(ns.Key).Append("](").Append(file).Append(")\n\n");
                var sb = new StringBuilder();
                sb.Append("# ").Append(ns.Key).Append("\n\n[← index](README.md)\n\n");
                foreach (var t in ns)
                {
                    string summary = Summary(DocId(t));
                    index.Append("- [`").Append(Name(t)).Append("`](").Append(file).Append('#').Append(Anchor(t)).Append(") — ").Append(FirstSentence(summary)).Append('\n');
                    WriteType(sb, t);
                }
                index.Append('\n');
                File.WriteAllText(Path.Combine(outDir, file), sb.ToString().Replace("\r", ""));
            }
            File.WriteAllText(Path.Combine(outDir, "README.md"), index.ToString());
            Console.WriteLine($"wrote {types.Count} types to {outDir}");
            return 0;
        }

        private static void WriteType(StringBuilder sb, Type t)
        {
            sb.Append("<a id=\"").Append(Anchor(t)).Append("\"></a>\n## ").Append(Kind(t)).Append(' ').Append(Name(t)).Append("\n\n");
            string s = Summary(DocId(t));
            if (s.Length > 0) sb.Append(s).Append("\n\n");
            if (t.IsEnum)
            {
                sb.Append("| 値 | 説明 |\n| --- | --- |\n");
                foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Static))
                    sb.Append("| `").Append(f.Name).Append("` | ").Append(Cell(Summary("F:" + Full(t) + "." + f.Name))).Append(" |\n");
                sb.Append('\n');
                return;
            }
            var flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var rows = new List<(string sig, string doc)>();
            foreach (var c in t.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
                rows.Add((Name(t).Split('<')[0] + "(" + Params(c.GetParameters()) + ")", Summary(DocId(c))));
            foreach (var p in t.GetProperties(flags).OrderBy(p => p.Name))
            {
                if (p.GetIndexParameters().Length > 0) continue;
                string acc = (p.GetMethod?.IsPublic == true ? "get; " : "") + (p.SetMethod?.IsPublic == true ? "set; " : "");
                rows.Add((TypeName(p.PropertyType) + " " + p.Name + " { " + acc + "}", Summary("P:" + Full(t) + "." + p.Name)));
            }
            foreach (var m in t.GetMethods(flags).Where(m => !m.IsSpecialName && m.DeclaringType == t).OrderBy(m => m.Name))
            {
                if (m.Name == "Equals" || m.Name == "GetHashCode" || m.Name == "ToString" || m.Name == "Deconstruct") continue;
                string generic = m.IsGenericMethod ? "<" + string.Join(", ", m.GetGenericArguments().Select(a => a.Name)) + ">" : "";
                rows.Add(((m.IsStatic ? "static " : "") + TypeName(m.ReturnType) + " " + m.Name + generic + "(" + Params(m.GetParameters()) + ")", Summary(DocId(m))));
            }
            foreach (var f in t.GetFields(flags).Where(f => !f.IsSpecialName))
                rows.Add(((f.IsLiteral ? "const " : f.IsStatic ? "static " : "") + TypeName(f.FieldType) + " " + f.Name, Summary("F:" + Full(t) + "." + f.Name)));
            if (rows.Count > 0)
            {
                sb.Append("| メンバー | 説明 |\n| --- | --- |\n");
                foreach (var r in rows) sb.Append("| `").Append(r.sig.Replace("|", "\\|")).Append("` | ").Append(Cell(r.doc)).Append(" |\n");
                sb.Append('\n');
            }
        }

        private static string Kind(Type t) => t.IsEnum ? "enum" : t.IsInterface ? "interface" : t.IsValueType ? "struct" : t.IsAbstract && t.IsSealed ? "static class" : t.IsAbstract ? "abstract class" : typeof(Delegate).IsAssignableFrom(t) ? "delegate" : "class";

        private static string Anchor(Type t) => Regex.Replace(Name(t).ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');

        private static string Name(Type t)
        {
            string n = t.IsNested ? Name(t.DeclaringType) + "." + t.Name : t.Name;
            int tick = n.IndexOf('`');
            if (tick >= 0) n = n.Substring(0, tick);
            if (t.IsGenericTypeDefinition)
            {
                var own = t.GetGenericArguments().Skip(t.IsNested ? t.DeclaringType.GetGenericArguments().Length : 0).Select(a => a.Name).ToArray();
                if (own.Length > 0) n += "<" + string.Join(", ", own) + ">";
            }
            return n;
        }

        private static string Full(Type t) => (t.FullName ?? t.Name).Replace('+', '.');

        private static string TypeName(Type t)
        {
            if (t.IsByRef) return TypeName(t.GetElementType());
            if (t.IsArray) return TypeName(t.GetElementType()) + "[]";
            if (t.IsGenericParameter) return t.Name;
            switch (t.FullName)
            {
                case "System.Void": return "void";
                case "System.Int32": return "int";
                case "System.Int64": return "long";
                case "System.UInt64": return "ulong";
                case "System.UInt32": return "uint";
                case "System.Single": return "float";
                case "System.Double": return "double";
                case "System.Boolean": return "bool";
                case "System.String": return "string";
                case "System.Byte": return "byte";
                case "System.Object": return "object";
            }
            string n = t.Name;
            int tick = n.IndexOf('`');
            if (tick >= 0) n = n.Substring(0, tick);
            if (t.IsGenericType) n += "<" + string.Join(", ", t.GetGenericArguments().Select(TypeName)) + ">";
            if (n.StartsWith("Nullable<")) n = n.Substring(9, n.Length - 10) + "?";
            return n;
        }

        private static string Params(ParameterInfo[] ps) => string.Join(", ", ps.Select(p =>
            (p.ParameterType.IsByRef ? (p.IsOut ? "out " : "ref ") : "") + TypeName(p.ParameterType) + " " + p.Name + (p.HasDefaultValue ? " = " + Default(p.DefaultValue) : "")));

        private static string Default(object v) => v == null ? "null" : v is string s ? "\"" + s + "\"" : v is bool b ? (b ? "true" : "false") : v is float f ? f.ToString(System.Globalization.CultureInfo.InvariantCulture) + "f" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);

        // ---- XML ドキュメントの ID ----

        private static string DocId(Type t) => "T:" + DocTypeName(t);

        private static string DocTypeName(Type t) => (t.FullName ?? (t.Namespace + "." + t.Name)).Replace('+', '.');

        private static string DocId(MethodBase m)
        {
            string name = m.IsConstructor ? "#ctor" : m.Name;
            if (m.IsGenericMethod) name += "``" + m.GetGenericArguments().Length;
            var ps = m.GetParameters();
            string args = ps.Length == 0 ? "" : "(" + string.Join(",", ps.Select(p => ParamDocName(p.ParameterType, m))) + ")";
            return "M:" + DocTypeName(m.DeclaringType) + "." + name + args;
        }

        private static string ParamDocName(Type t, MethodBase m)
        {
            if (t.IsByRef) return ParamDocName(t.GetElementType(), m) + "@";
            if (t.IsArray) return ParamDocName(t.GetElementType(), m) + "[]";
            if (t.IsGenericParameter)
                return t.DeclaringMethod != null ? "``" + t.GenericParameterPosition : "`" + t.GenericParameterPosition;
            if (t.IsGenericType)
            {
                string def = t.GetGenericTypeDefinition().FullName;
                def = def.Substring(0, def.IndexOf('`')).Replace('+', '.');
                return def + "{" + string.Join(",", t.GetGenericArguments().Select(a => ParamDocName(a, m))) + "}";
            }
            return t.FullName.Replace('+', '.');
        }

        private static string Summary(string id)
        {
            if (!docs.TryGetValue(id, out var e)) return "";
            var s = e.Element("summary");
            return s == null ? "" : Text(s);
        }

        private static string Text(XElement e)
        {
            var sb = new StringBuilder();
            foreach (var n in e.Nodes())
            {
                if (n is XText tx) sb.Append(tx.Value);
                else if (n is XElement x)
                {
                    if (x.Name == "see" || x.Name == "seealso")
                    {
                        string cref = (string)x.Attribute("cref") ?? (string)x.Attribute("langword") ?? "";
                        if (cref.Length > 2 && cref[1] == ':') cref = cref.Substring(2);
                        cref = Regex.Replace(cref, @"`+\d+", "").Replace("{", "<").Replace("}", ">");
                        int paren = cref.IndexOf('(');
                        if (paren >= 0) cref = cref.Substring(0, paren);
                        cref = cref.Replace("GameMind.Explainability.", "").Replace("GameMind.Neural.", "").Replace("GameMind.Training.", "").Replace("GameMind.", "");
                        sb.Append('`').Append(cref).Append('`');
                    }
                    else if (x.Name == "c" || x.Name == "paramref" || x.Name == "typeparamref") sb.Append('`').Append(x.Value.Length > 0 ? x.Value : (string)x.Attribute("name")).Append('`');
                    else sb.Append(Text(x));
                }
            }
            return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        }

        private static string Cell(string s) => s.Replace("|", "\\|");

        private static string FirstSentence(string s)
        {
            // 括弧の中の「。」では切らない
            int depth = 0;
            for (int k = 0; k < s.Length; k++)
            {
                char c = s[k];
                if (c == '（' || c == '(') depth++;
                else if ((c == '）' || c == ')') && depth > 0) depth--;
                else if (c == '。' && depth == 0) return s.Substring(0, k + 1);
            }
            int i = s.IndexOf(". ", StringComparison.Ordinal);
            return i >= 0 ? s.Substring(0, i + 1) : s;
        }
    }
}
