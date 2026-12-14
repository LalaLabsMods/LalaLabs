using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Diagnostics;
using System.Reflection.Emit;

namespace LalaTrainer.Runtime;

// No unsafe pointer dereferences or game function calls. All reads are OS-checked copies.
internal sealed class NativeRead
{
    internal sealed class Layout
    {
        public int Size { get; set; }
        public string? NativeType { get; set; }
        public Dictionary<string, int> Fields { get; set; } = [];
    }
    internal sealed class LayoutFile
    {
        public string Version { get; set; } = "";
        public string[] CompatibleVersions {get;set;}=[];
        public Dictionary<string, Layout> Types { get; set; } = [];
    }
    private readonly LayoutFile layout;
    private readonly Func<nint,int,byte[]>? testMemory;
    private int remaining = 12 * 1024 * 1024;
    private long deadline;
    private int readsRemaining = int.MaxValue;
    internal bool BudgetExhausted => remaining < 0 || readsRemaining <= 0 || deadline != 0 && Stopwatch.GetTimestamp() >= deadline;
    public string Version { get; }
    public string MapperLayoutStatus => mapLayoutValid ? "Validated" : mapLayoutError;
    private bool papProofChecked;
    private string? papProofError;
    private PapProof? loadedProof;
    private bool mapLayoutValid;
    private string mapLayoutError = "Map layout was not validated.";
    private sealed class CodeProof { public int Rva { get; set; } public string Hex { get; set; } = ""; }
    private sealed class PapProof
    {
        public string ClientStructsVersion { get; set; } = "";
        public int HeaderOffset { get; set; }
        public int HeaderSize { get; set; }
        public CodeProof[] Code { get; set; } = [];
    }
    internal NativeRead(LayoutFile testLayout,Func<nint,int,byte[]>? memory = null) { layout = testLayout;testMemory=memory; Version = "TestMemory"; }
    private static readonly Lazy<NativeRead> validatedLayout = new(() => new NativeRead(true));
    public NativeRead()
    {
        var validated = validatedLayout.Value;
        layout=validated.layout;Version=validated.Version;
        mapLayoutValid=validated.mapLayoutValid;mapLayoutError=validated.mapLayoutError;
    }
    private NativeRead(bool validate, LayoutFile? profile = null)
    {
        using var stream = typeof(NativeRead).Assembly.GetManifestResourceStream("LalaTrainer.NativeLayouts.json")!;
        layout = profile ?? JsonSerializer.Deserialize<LayoutFile>(stream)!;
        var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "FFXIVClientStructs")
            ?? Assembly.Load("FFXIVClientStructs");
        Version = assembly.GetName().Version?.ToString() ?? "";
        if (!SupportsVersion(layout,Version))
            throw new InvalidOperationException($"Runtime capture supports ClientStructs {layout.Version}; installed {Version}. No native reads performed.");
        // Check the shipped offsets against the actually loaded assembly, including nonpublic backing arrays.
        var nativeTypes = assembly.GetTypes();
        foreach (var (name, typeLayout) in layout.Types)
        {
            var type = nativeTypes.SingleOrDefault(t => (typeLayout.NativeType is {} qualified?t.FullName==qualified:t.Name==name)
                && t.StructLayoutAttribute?.Value == LayoutKind.Explicit);
            if (type is null) throw new InvalidOperationException("Native layout type unavailable: " + name);
            if (type.StructLayoutAttribute!.Size != typeLayout.Size)
                throw new InvalidOperationException("Native structure size changed: " + name);
            foreach (var (fieldName, offset) in typeLayout.Fields)
            {
                var field = type.GetField(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (field?.GetCustomAttribute<FieldOffsetAttribute>()?.Value != offset)
                    throw new InvalidOperationException("Native layout changed: " + name + "." + fieldName);
            }
        }
        try
        {
            var resource = nativeTypes.Single(t => t.Name == "SkeletonResourceHandle");
            if (resource.GetField("SkeletonData")!.FieldType.IsPointer)
                throw new InvalidDataException("Expected inline skeleton header.");
            var map = resource.GetField("SkeletonMapperDict1")!.FieldType;
            var operations = map.GetField("WithOps")?.FieldType ?? map;
            var tree = operations.GetField("Tree")!.FieldType;
            var node = tree.GetField("Head")!.FieldType.GetElementType()!;
            var pair = node.GetField("_Myval")!.FieldType;
            static void Offset(Type t, string field, int expected)
            { if (ManagedFieldOffset(t, field) != expected) throw new InvalidDataException("Map layout differs: " + field); }
            if (operations != map) Offset(map, "WithOps", 0);
            Offset(operations, "Tree", 0); Offset(tree, "Head", 0); Offset(tree, "LongCount", 8);
            Offset(node, "_Left", 0); Offset(node, "_Parent", 8); Offset(node, "_Right", 16);
            Offset(node, "_Isnil", 25); Offset(node, "_Myval", 32);
            Offset(pair, "Item1", 0); Offset(pair, "Item2", 8);
            mapLayoutValid = true; mapLayoutError = "";
        }
        catch (Exception ex) { mapLayoutError = "Mapper dictionary layout unavailable: " + ex.Message; }
    }
    public int Size(string type) => layout.Types[type].Size;
    internal static bool SupportsVersion(LayoutFile profile,string version)
        =>version==profile.Version||profile.CompatibleVersions.Contains(version,StringComparer.Ordinal);
    private static int ManagedFieldOffset(Type type, string name)
    {
        // Marshal.OffsetOf applies interop bool marshalling to sequential structs. We need the in-memory CLR layout.
        var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidDataException("Native field unavailable: " + name);
        var method = new DynamicMethod("DiagnosticFieldOffset", typeof(int), Type.EmptyTypes, typeof(NativeRead).Module, true);
        var il = method.GetILGenerator(); var local = il.DeclareLocal(type);
        il.Emit(OpCodes.Ldloca_S, local); il.Emit(OpCodes.Ldflda, field); il.Emit(OpCodes.Conv_I);
        il.Emit(OpCodes.Ldloca_S, local); il.Emit(OpCodes.Conv_I); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Conv_I4); il.Emit(OpCodes.Ret);
        return ((Func<int>)method.CreateDelegate(typeof(Func<int>)))();
    }
    public nint Field(nint address, string type, string field) => checked(address + layout.Types[type].Fields[field]);
    public void ResetBudget(double? milliseconds = null,int maxReads = int.MaxValue)
    {
        remaining = 12 * 1024 * 1024;readsRemaining=maxReads;
        deadline=milliseconds is {} ms ? Stopwatch.GetTimestamp()+(long)(ms*Stopwatch.Frequency/1000) : 0;
    }

    public byte[] LoadedPapHeaderBytes(nint pap)
    {
        var proof=loadedProof;
        if(proof is null)
        {
            using var stream = typeof(NativeRead).Assembly.GetManifestResourceStream("LalaTrainer.PapLoaderProof.json")
                ?? throw new InvalidDataException("PAP loader proof is missing.");
            proof=loadedProof=JsonSerializer.Deserialize<PapProof>(stream)!;
        }
        if (!papProofChecked)
        {
            papProofChecked = true;
            try
            {
                if (proof.ClientStructsVersion != Version || proof.HeaderOffset + 8 != layout.Types["PartialAnimationPackResourceHandle"].Fields["AnimationCount"])
                    throw new InvalidDataException("PAP loader profile/version does not match the native layout.");
                using var process = Process.GetCurrentProcess();
                var module = process.MainModule ?? throw new InvalidDataException("Game module unavailable.");
                if (!module.ModuleName.Equals("ffxiv_dx11.exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("PAP loader verification is only available inside ffxiv_dx11.exe.");
                foreach (var code in proof.Code)
                {
                    var expected = Convert.FromHexString(code.Hex);
                    if (code.Rva < 0 || code.Rva + expected.Length > module.ModuleMemorySize
                        || !Bytes(module.BaseAddress + code.Rva, expected.Length).AsSpan().SequenceEqual(expected))
                        throw new InvalidDataException("Live PAP loader/parser code differs from the inspected build; header read disabled.");
                }
            }
            catch (Exception ex)
            {
                // A monitoring deadline is temporary, not proof that this game
                // build is unsupported. Retry validation in a later budgeted slice.
                if(BudgetExhausted) { papProofChecked=false;papProofError=null;throw; }
                papProofError = ex.Message;
            }
        }
        if (papProofError is not null) throw new InvalidDataException(papProofError);
        var address = checked(pap + proof.HeaderOffset);
        var first = Bytes(address, proof.HeaderSize);
        if (!first.AsSpan().SequenceEqual(Bytes(address, proof.HeaderSize))) throw new InvalidDataException("Loaded PAP header changed during read.");
        return first;
    }

    internal void ValidateTestMapLayout() => mapLayoutValid = true;
    public (uint Key, nint Value)[] MapperEntries(nint field)
    {
        if (!mapLayoutValid) throw new InvalidDataException(mapLayoutError);
        var header = Bytes(field, 16); var head = (nint)BitConverter.ToInt64(header);
        var count = BitConverter.ToInt64(header, 8);
        if (count < 0 || count > 64) throw new InvalidDataException("Mapper dictionary count exceeds capture limit.");
        if (head == 0 && count == 0) return [];
        var sentinel = Bytes(head, 32);
        if (sentinel[25] != 1) throw new InvalidDataException("Mapper dictionary sentinel is invalid.");
        var pending = new Stack<nint>(); pending.Push((nint)BitConverter.ToInt64(sentinel, 8));
        var visited = new HashSet<nint>(); var result = new List<(uint, nint)>();
        var stable = new List<(nint Address, byte[] Bytes)>();
        while (pending.Count > 0)
        {
            var node = pending.Pop(); if (node == head) continue;
            if (node == 0 || !visited.Add(node) || visited.Count > count) throw new InvalidDataException("Mapper dictionary changed or contains a cycle.");
            var value = Bytes(node, 48);
            if (value[25] != 0) throw new InvalidDataException("Unexpected mapper dictionary node.");
            result.Add((BitConverter.ToUInt32(value, 32), (nint)BitConverter.ToInt64(value, 40)));
            pending.Push((nint)BitConverter.ToInt64(value)); pending.Push((nint)BitConverter.ToInt64(value, 16));
            stable.Add((node, value));
        }
        if (result.Count != count || !header.AsSpan().SequenceEqual(Bytes(field, 16))
            || !sentinel.AsSpan().SequenceEqual(Bytes(head, 32))
            || stable.Any(s => !s.Bytes.AsSpan().SequenceEqual(Bytes(s.Address, 48))))
            throw new InvalidDataException("Mapper dictionary changed during capture.");
        if (result.Select(x => x.Item1).Distinct().Count() != result.Count) throw new InvalidDataException("Mapper dictionary contains duplicate keys.");
        return result.OrderBy(x => x.Item1).ToArray();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(nint process, nint address, [Out] byte[] buffer, nuint size, out nuint read);

    public byte[] Bytes(nint address, int size)
    {
        if (BudgetExhausted || --readsRemaining < 0) throw new InvalidDataException("Native capture time/read budget exceeded.");
        if (size < 0 || size > 4 * 1024 * 1024 || (remaining -= size) < 0)
            throw new InvalidDataException("Native capture read budget exceeded.");
        if (size == 0) return [];
        var value = (long)address;
        if (value < 0x10000 || value > 0x00007FFFFFFFFFFF - size)
            throw new InvalidDataException("Native resource unavailable.");
        if(testMemory is {} memory)
        {
            var copy=memory(address,size);
            if(copy.Length!=size)throw new InvalidDataException("Incomplete test memory read.");
            return copy.ToArray();
        }
        var bytes = new byte[size];
        if (!ReadProcessMemory(-1, address, bytes, (nuint)size, out var read) || read != (nuint)size)
            throw new InvalidDataException("Native resource changed or is unreadable; sample unavailable.");
        return bytes;
    }
    public nint Ptr(nint p) => (nint)BitConverter.ToInt64(Bytes(p, 8));
    public int Int(nint p) => BitConverter.ToInt32(Bytes(p, 4));
    public ushort UShort(nint p) => BitConverter.ToUInt16(Bytes(p, 2));
    public float Float(nint p)
    {
        var f = BitConverter.ToSingle(Bytes(p, 4));
        if (!float.IsFinite(f)) throw new InvalidDataException("Non-finite native value; sample unavailable.");
        return f;
    }
    public byte Byte(nint p) => Bytes(p, 1)[0];
    public nint Pointer(nint p, string type, string field) => Ptr(Field(p, type, field));
    public byte[] Array(nint field, int stride, int maxCount)
    {
        var before = Bytes(field, 16);
        var count = BitConverter.ToInt32(before, 8);
        var capacity = BitConverter.ToInt32(before, 12) & 0x3FFFFFFF;
        if (count < 0 || count > maxCount || capacity < count) throw new InvalidDataException("Native array dimensions unavailable.");
        var result = Bytes((nint)BitConverter.ToInt64(before), checked(count * stride));
        if (!before.AsSpan().SequenceEqual(Bytes(field, 16))) throw new InvalidDataException("Native array changed during sample.");
        return result;
    }
    public short[] Shorts(nint field, int max = 2048)
    {
        var b = Array(field, 2, max);
        return Enumerable.Range(0, b.Length / 2).Select(i => BitConverter.ToInt16(b, i * 2)).ToArray();
    }
    public string CString(nint address, int max = 256)
    {
        if (address == 0) return "";
        var bytes = new List<byte>();
        while (bytes.Count < max)
        {
            var cursor = checked(address + bytes.Count);
            var blockSize = Math.Min(Math.Min(32, max - bytes.Count), 4096 - (int)((long)cursor & 4095));
            byte[] block;
            try { block = Bytes(cursor, blockSize); }
            catch (InvalidDataException) { block = Bytes(cursor, 1); }
            foreach (var b in block)
            {
                if (b == 0) return Encoding.UTF8.GetString(bytes.ToArray());
                bytes.Add(b);
            }
        }
        throw new InvalidDataException("Native string exceeds diagnostic limit.");
    }
    public string HkString(nint field) => CString((nint)((long)Ptr(field) & ~1L));
    public string ResourcePath(nint handle)
    {
        var field = Field(handle, "ResourceHandle", "FileName");
        var header = Bytes(field, 32);
        var length = BitConverter.ToInt64(header, 16); var capacity = BitConverter.ToInt64(header, 24);
        if (length < 0 || length > 4096 || capacity < length) throw new InvalidDataException("Resource path unavailable.");
        var data = capacity < 16 ? header[..(int)length] : Bytes((nint)BitConverter.ToInt64(header), (int)length);
        if (!header.AsSpan().SequenceEqual(Bytes(field, 32))) throw new InvalidDataException("Resource changed during sample.");
        return Encoding.UTF8.GetString(data);
    }
    public static float[][] Transforms(byte[] bytes)
    {
        if (bytes.Length % 48 != 0) throw new InvalidDataException("Invalid transform dimensions.");
        var result = new float[bytes.Length / 48][];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = Enumerable.Range(0, 12).Select(k => BitConverter.ToSingle(bytes, i * 48 + k * 4)).ToArray();
            if (result[i].Any(f => !float.IsFinite(f))) throw new InvalidDataException("Non-finite pose; sample unavailable.");
        }
        return result;
    }
}
