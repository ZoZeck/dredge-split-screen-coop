using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

// AsmDump <assembly.dll> <outDir>
// 1) types.txt   - every type with its fields and methods
// 2) calls.csv   - every call site: caller type;caller method;callee owner;callee name

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: AsmDump <assembly.dll> <outDir>");
    return 1;
}

string asmPath = args[0];
string outDir = args[1];
Directory.CreateDirectory(outDir);

using var fs = File.OpenRead(asmPath);
using var pe = new PEReader(fs);
var md = pe.GetMetadataReader();

string TypeName(TypeDefinitionHandle h)
{
    var t = md.GetTypeDefinition(h);
    string name = md.GetString(t.Name);
    var decl = t.GetDeclaringType();
    if (!decl.IsNil) return TypeName(decl) + "/" + name;
    string ns = md.GetString(t.Namespace);
    return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
}

string TypeRefName(TypeReferenceHandle h)
{
    var t = md.GetTypeReference(h);
    string name = md.GetString(t.Name);
    var scope = t.ResolutionScope;
    if (scope.Kind == HandleKind.TypeReference)
        return TypeRefName((TypeReferenceHandle)scope) + "/" + name;
    string ns = md.GetString(t.Namespace);
    return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
}

string EntityName(EntityHandle h) => h.Kind switch
{
    HandleKind.TypeDefinition => TypeName((TypeDefinitionHandle)h),
    HandleKind.TypeReference => TypeRefName((TypeReferenceHandle)h),
    HandleKind.TypeSpecification => "<spec>",
    HandleKind.ModuleReference => "<module>",
    HandleKind.MethodDefinition => TypeName(md.GetMethodDefinition((MethodDefinitionHandle)h).GetDeclaringType()),
    _ => "<?>"
};

// ---------- 1. types.txt ----------
var sb = new StringBuilder();
var sigProvider = new NameSigProvider();
foreach (var tdh in md.TypeDefinitions)
{
    var td = md.GetTypeDefinition(tdh);
    string full = TypeName(tdh);
    string baseName = td.BaseType.IsNil ? "" : " : " + EntityName(td.BaseType);
    sb.Append(full).Append(baseName).AppendLine();
    foreach (var fh in td.GetFields())
    {
        var f = md.GetFieldDefinition(fh);
        string ft;
        try { ft = f.DecodeSignature(sigProvider, null); } catch { ft = "?"; }
        sb.Append("    field ").Append(ft).Append(' ').Append(md.GetString(f.Name)).AppendLine();
    }
    foreach (var mh in td.GetMethods())
    {
        var m = md.GetMethodDefinition(mh);
        string sig;
        try
        {
            var s = m.DecodeSignature(sigProvider, null);
            sig = s.ReturnType + "(" + string.Join(", ", s.ParameterTypes) + ")";
        }
        catch { sig = "?()"; }
        sb.Append("    method ").Append(sig).Append(' ').Append(md.GetString(m.Name)).AppendLine();
    }
}
File.WriteAllText(Path.Combine(outDir, "types.txt"), sb.ToString());

// ---------- 2. calls.csv ----------
var calls = new StringBuilder("caller_type;caller_method;callee_type;callee_method\n");
int bodies = 0;
foreach (var tdh in md.TypeDefinitions)
{
    var td = md.GetTypeDefinition(tdh);
    string callerType = TypeName(tdh);
    foreach (var mh in td.GetMethods())
    {
        var m = md.GetMethodDefinition(mh);
        if (m.RelativeVirtualAddress == 0) continue;
        string callerMethod = md.GetString(m.Name);
        MethodBodyBlock body;
        try { body = pe.GetMethodBody(m.RelativeVirtualAddress); } catch { continue; }
        bodies++;
        foreach (var tok in IlScanner.Calls(body.GetILBytes()!))
        {
            var h = MetadataTokens.EntityHandle(tok);
            (string owner, string name) = Resolve(h);
            if (name == null) continue;
            calls.Append(callerType).Append(';').Append(callerMethod).Append(';')
                 .Append(owner).Append(';').Append(name).Append('\n');
        }
    }
}
File.WriteAllText(Path.Combine(outDir, "calls.csv"), calls.ToString());

Console.WriteLine($"types: {md.TypeDefinitions.Count}, method bodies: {bodies}");
Console.WriteLine($"-> {Path.Combine(outDir, "types.txt")}");
Console.WriteLine($"-> {Path.Combine(outDir, "calls.csv")}");
return 0;

(string, string) Resolve(EntityHandle h)
{
    switch (h.Kind)
    {
        case HandleKind.MethodDefinition:
        {
            var m = md.GetMethodDefinition((MethodDefinitionHandle)h);
            return (TypeName(m.GetDeclaringType()), md.GetString(m.Name));
        }
        case HandleKind.MemberReference:
        {
            var r = md.GetMemberReference((MemberReferenceHandle)h);
            return (EntityName(r.Parent), md.GetString(r.Name));
        }
        case HandleKind.MethodSpecification:
        {
            var s = md.GetMethodSpecification((MethodSpecificationHandle)h);
            return Resolve(s.Method);
        }
        default:
            return (null!, null!);
    }
}

static class IlScanner
{
    // operand size per 1-byte opcode; -1 = switch, -2 = 0xFE prefix
    static readonly int[] One = BuildOne();
    static readonly int[] Two = BuildTwo();

    static int[] BuildOne()
    {
        var t = new int[256];
        void Set(int size, params int[] ops) { foreach (var o in ops) t[o] = size; }
        Set(1, 0x0E, 0x0F, 0x10, 0x11, 0x12, 0x13, 0x1F, 0x2B, 0x2C, 0x2D,
               0x2E, 0x2F, 0x30, 0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0xDE);
        Set(4, 0x20, 0x22, 0x27, 0x28, 0x29, 0x38, 0x39, 0x3A, 0x3B, 0x3C, 0x3D,
               0x3E, 0x3F, 0x40, 0x41, 0x42, 0x43, 0x44, 0x6F, 0x70, 0x71, 0x72,
               0x73, 0x74, 0x75, 0x79, 0x7B, 0x7C, 0x7D, 0x7E, 0x7F, 0x80, 0x81,
               0x8C, 0x8D, 0x8F, 0xA3, 0xA4, 0xA5, 0xC2, 0xC6, 0xD0, 0xDD);
        Set(8, 0x21, 0x23);
        t[0x45] = -1;   // switch
        t[0xFE] = -2;   // prefix
        return t;
    }

    static int[] BuildTwo()
    {
        var t = new int[256];
        void Set(int size, params int[] ops) { foreach (var o in ops) t[o] = size; }
        Set(2, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E);
        Set(4, 0x06, 0x07, 0x15, 0x16, 0x1C);
        Set(1, 0x12, 0x19);
        return t;
    }

    public static IEnumerable<int> Calls(byte[] il)
    {
        int i = 0, n = il.Length;
        while (i < n)
        {
            byte op = il[i];
            int size = One[op];
            if (size == -2)
            {
                if (i + 1 >= n) yield break;
                byte op2 = il[i + 1];
                int s2 = Two[op2];
                if ((op2 == 0x06 || op2 == 0x07) && i + 2 + 4 <= n)
                    yield return BitConverter.ToInt32(il.AsSpan(i + 2, 4));
                i += 2 + s2;
                continue;
            }
            if (size == -1)
            {
                if (i + 5 > n) yield break;
                int cases = BitConverter.ToInt32(il.AsSpan(i + 1, 4));
                i += 5 + cases * 4;
                continue;
            }
            if ((op == 0x28 || op == 0x6F || op == 0x73) && i + 1 + 4 <= n)
                yield return BitConverter.ToInt32(il.AsSpan(i + 1, 4));
            i += 1 + size;
        }
    }

}

sealed class NameSigProvider : ISignatureTypeProvider<string, object?>
{
    public string GetArrayType(string e, ArrayShape s) => e + "[]";
    public string GetByReferenceType(string e) => e + "&";
    public string GetFunctionPointerType(MethodSignature<string> s) => "fnptr";
    public string GetGenericInstantiation(string g, ImmutableArray<string> a) => g + "<" + string.Join(",", a) + ">";
    public string GetGenericMethodParameter(object? _, int i) => "!!" + i;
    public string GetGenericTypeParameter(object? _, int i) => "!" + i;
    public string GetModifiedType(string m, string u, bool r) => u;
    public string GetPinnedType(string e) => e;
    public string GetPointerType(string e) => e + "*";
    public string GetPrimitiveType(PrimitiveTypeCode c) => c.ToString();
    public string GetSZArrayType(string e) => e + "[]";
    public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte _)
    {
        var t = r.GetTypeDefinition(h);
        string ns = r.GetString(t.Namespace);
        string nm = r.GetString(t.Name);
        return string.IsNullOrEmpty(ns) ? nm : ns + "." + nm;
    }
    public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte _)
    {
        var t = r.GetTypeReference(h);
        string ns = r.GetString(t.Namespace);
        string nm = r.GetString(t.Name);
        return string.IsNullOrEmpty(ns) ? nm : ns + "." + nm;
    }
    public string GetTypeFromSpecification(MetadataReader r, object? g, TypeSpecificationHandle h, byte b)
        => r.GetTypeSpecification(h).DecodeSignature(this, g);
}
