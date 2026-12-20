// 反射 dump：不加载程序集，直接读 .NET 元数据
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

var dll = args.Length > 0 ? args[0] : "libs/REE-Lib.dll";
var filter = args.Length > 1 ? args[1] : "";

using var fs = File.OpenRead(dll);
using var pe = new PEReader(fs);
var md = pe.GetMetadataReader();

string TypeName(TypeDefinitionHandle h)
{
    var t = md.GetTypeDefinition(h);
    var ns = md.GetString(t.Namespace);
    var n = md.GetString(t.Name);
    var decl = t.GetDeclaringType();
    if (!decl.IsNil) return TypeName(decl) + "+" + n;
    return string.IsNullOrEmpty(ns) ? n : ns + "." + n;
}

var count = 0;
foreach (var th in md.TypeDefinitions)
{
    var t = md.GetTypeDefinition(th);
    var full = TypeName(th);
    if (filter.Length > 0 && !full.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;

    Console.WriteLine($"\n=== {full}");
    count++;

    foreach (var fh in t.GetFields())
    {
        var f = md.GetFieldDefinition(fh);
        var acc = (f.Attributes & System.Reflection.FieldAttributes.FieldAccessMask) switch
        {
            System.Reflection.FieldAttributes.Public => "public",
            System.Reflection.FieldAttributes.Family => "protected",
            System.Reflection.FieldAttributes.Assembly => "internal",
            System.Reflection.FieldAttributes.Private => "private",
            _ => "?"
        };
        Console.WriteLine($"  field {acc} {md.GetString(f.Name)}");
    }

    foreach (var mh in t.GetMethods())
    {
        var m = md.GetMethodDefinition(mh);
        string acc = (m.Attributes & System.Reflection.MethodAttributes.MemberAccessMask) switch
        {
            System.Reflection.MethodAttributes.Public => "public",
            System.Reflection.MethodAttributes.Family => "protected",
            System.Reflection.MethodAttributes.Assembly => "internal",
            System.Reflection.MethodAttributes.Private => "private",
            _ => "?"
        };
        var name = md.GetString(m.Name);
        if (name.StartsWith("get_") || name.StartsWith("set_") || name.StartsWith("add_") || name.StartsWith("remove_")) continue;
        Console.WriteLine($"  {acc} {name}()");
    }
}
Console.WriteLine($"\n// types: {count}");

