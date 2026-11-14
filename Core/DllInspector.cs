using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace SptModManager.Core
{
    public enum DllKind { NotManaged, Library, ClientPlugin, Patcher, ServerMod }

    public class PluginInfo { public string Guid, Name, Version; }

    public class DependencyInfo { public string Guid; public bool Hard; public string VersionRange; }

    public class DllInfo
    {
        public DllKind Kind = DllKind.NotManaged;
        public List<PluginInfo> Plugins = new List<PluginInfo>();
        public PluginInfo Server;           // SPT 4 server mod metadata (guid / name / version), when found
        public List<string> References = new List<string>();
        public List<DependencyInfo> Dependencies = new List<DependencyInfo>();   // [BepInDependency]
        public List<string> Namespaces = new List<string>();                     // to find the mod in stack traces
        public string AssemblyName, AssemblyVersion;
    }

    /// <summary>Reads what a mod DLL is without loading it: BepInEx plugin (with its GUID / name / version from [BepInPlugin]),
    /// BepInEx patcher, SPT server mod (with the values of its mod metadata) or a plain library.</summary>
    public static class DllInspector
    {
        public static DllInfo Inspect(string path)
        {
            var info = new DllInfo();
            try
            {
                using var fs = File.OpenRead(path);
                using var pe = new PEReader(fs);
                if (!pe.HasMetadata) return info;
                var md = pe.GetMetadataReader();
                info.Kind = DllKind.Library;
                if (md.IsAssembly)
                {
                    var a = md.GetAssemblyDefinition();
                    info.AssemblyName = md.GetString(a.Name);
                    info.AssemblyVersion = a.Version.ToString();
                }
                foreach (var h in md.AssemblyReferences) info.References.Add(md.GetString(md.GetAssemblyReference(h).Name));

                bool refsBepInEx = info.References.Any(r => r.Equals("BepInEx", StringComparison.OrdinalIgnoreCase));
                bool refsCecil = info.References.Any(r => r.StartsWith("Mono.Cecil", StringComparison.OrdinalIgnoreCase));
                bool refsSpt = info.References.Any(r => r.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase));

                // [BepInPlugin("guid", "name", "version")]
                foreach (var th in md.TypeDefinitions)
                {
                    var td = md.GetTypeDefinition(th);
                    foreach (var ah in td.GetCustomAttributes())
                    {
                        var ca = md.GetCustomAttribute(ah);
                        var an = AttributeName(md, ca);
                        if (an == "BepInDependency") { var d = ReadDependency(md, ca); if (d != null && !info.Dependencies.Any(x => x.Guid == d.Guid)) info.Dependencies.Add(d); continue; }
                        if (an != "BepInPlugin") continue;
                        var p = ReadThreeStrings(md, ca);
                        if (p != null) info.Plugins.Add(p);
                    }
                }

                var ns = new HashSet<string>(StringComparer.Ordinal);
                foreach (var th in md.TypeDefinitions)
                {
                    var n = md.GetString(md.GetTypeDefinition(th).Namespace);
                    if (string.IsNullOrEmpty(n) || n.StartsWith("System") || n.StartsWith("Microsoft") || n.StartsWith("<")) continue;
                    var parts = n.Split('.');
                    ns.Add(parts.Length > 1 ? parts[0] + "." + parts[1] : parts[0]);
                }
                info.Namespaces = ns.Take(40).ToList();

                if (info.Plugins.Count > 0) info.Kind = DllKind.ClientPlugin;
                else if (refsSpt)
                {
                    info.Kind = DllKind.ServerMod;
                    info.Server = ReadServerMetadata(md, pe);
                    // helper DLL of a server mod (no metadata of its own) – unless it registers server classes
                    if (info.Server == null && !HasType(md, "AbstractModMetadata") && !info.References.Any(r => r.Equals("SPTarkov.DI", StringComparison.OrdinalIgnoreCase)))
                        info.Kind = DllKind.Library;
                }
                else if (refsCecil && HasMethod(md, "get_TargetDLLs") && HasMethod(md, "Patch")) info.Kind = DllKind.Patcher;
                else if (refsBepInEx && HasMethod(md, "get_TargetDLLs")) info.Kind = DllKind.Patcher;
            }
            catch { /* not a .NET file or unreadable: NotManaged / Library */ }
            return info;
        }

        private static string AttributeName(MetadataReader md, CustomAttribute ca)
        {
            EntityHandle typeHandle;
            if (ca.Constructor.Kind == HandleKind.MemberReference) typeHandle = md.GetMemberReference((MemberReferenceHandle)ca.Constructor).Parent;
            else if (ca.Constructor.Kind == HandleKind.MethodDefinition) typeHandle = md.GetMethodDefinition((MethodDefinitionHandle)ca.Constructor).GetDeclaringType();
            else return null;
            return TypeName(md, typeHandle);
        }

        private static string TypeName(MetadataReader md, EntityHandle h)
        {
            switch (h.Kind)
            {
                case HandleKind.TypeReference: return md.GetString(md.GetTypeReference((TypeReferenceHandle)h).Name);
                case HandleKind.TypeDefinition: return md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)h).Name);
                default: return null;
            }
        }

        private static PluginInfo ReadThreeStrings(MetadataReader md, CustomAttribute ca)
        {
            try
            {
                var r = md.GetBlobReader(ca.Value);
                if (r.ReadUInt16() != 1) return null;
                return new PluginInfo { Guid = r.ReadSerializedString(), Name = r.ReadSerializedString(), Version = r.ReadSerializedString() };
            }
            catch { return null; }
        }

        /// <summary>[BepInDependency("guid", DependencyFlags flags)] or [BepInDependency("guid", "version range")].</summary>
        private static DependencyInfo ReadDependency(MetadataReader md, CustomAttribute ca)
        {
            try
            {
                bool secondIsString = false;
                if (ca.Constructor.Kind == HandleKind.MemberReference)
                {
                    var sig = md.GetBlobReader(md.GetMemberReference((MemberReferenceHandle)ca.Constructor).Signature);
                    sig.ReadSignatureHeader();
                    int count = sig.ReadCompressedInteger();
                    sig.ReadSignatureTypeCode();                      // return type (void)
                    if (count >= 2) { sig.ReadSignatureTypeCode(); secondIsString = sig.ReadSignatureTypeCode() == SignatureTypeCode.String; }
                    else if (count == 1) return null;
                }
                var r = md.GetBlobReader(ca.Value);
                if (r.ReadUInt16() != 1) return null;
                var d = new DependencyInfo { Guid = r.ReadSerializedString(), Hard = true };
                if (secondIsString) d.VersionRange = r.ReadSerializedString();
                else d.Hard = (r.ReadInt32() & 2) == 0;              // DependencyFlags.SoftDependency = 2
                return string.IsNullOrEmpty(d.Guid) ? null : d;
            }
            catch { return null; }
        }

        private static bool HasMethod(MetadataReader md, string name)
            => md.MethodDefinitions.Any(h => md.GetString(md.GetMethodDefinition(h).Name) == name);

        private static bool HasType(MetadataReader md, string baseName)
            => md.TypeDefinitions.Any(h => { var t = md.GetTypeDefinition(h); return !t.BaseType.IsNil && TypeName(md, t.BaseType) == baseName; });

        /// <summary>SPT 4 server mods describe themselves in a record deriving from AbstractModMetadata, with the values
        /// assigned in its constructor: ldstr "value" … stfld &lt;ModGuid&gt;k__BackingField. The strings are read from that IL.</summary>
        private static PluginInfo ReadServerMetadata(MetadataReader md, PEReader pe)
        {
            foreach (var th in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(th);
                // derived from AbstractModMetadata, or (newer SPT 4.1 mods) its own record with a ModGuid property
                bool isMeta = !td.BaseType.IsNil && TypeName(md, td.BaseType) == "AbstractModMetadata";
                if (!isMeta)
                    foreach (var fh in td.GetFields())
                        if (md.GetString(md.GetFieldDefinition(fh).Name) == "<ModGuid>k__BackingField") { isMeta = true; break; }
                if (!isMeta) continue;
                var res = new PluginInfo();
                foreach (var mh in td.GetMethods())
                {
                    var m = md.GetMethodDefinition(mh);
                    if (m.RelativeVirtualAddress == 0) continue;
                    string mname = md.GetString(m.Name);
                    byte[] il;
                    try { il = pe.GetMethodBody(m.RelativeVirtualAddress).GetILBytes(); } catch { continue; }
                    if (mname == ".ctor") ScanAssignments(md, il, res);
                    else if (mname.StartsWith("get_")) ScanGetter(md, il, mname.Substring(4), res); // expression-bodied overrides: => "value"
                }
                if (res.Guid != null || res.Name != null) return res;
            }
            return null;
        }

        private static string Member(MetadataReader md, int token)
        {
            try
            {
                var h = MetadataTokens.EntityHandle(token);
                switch (h.Kind)
                {
                    case HandleKind.FieldDefinition: return md.GetString(md.GetFieldDefinition((FieldDefinitionHandle)h).Name);
                    case HandleKind.MethodDefinition: return md.GetString(md.GetMethodDefinition((MethodDefinitionHandle)h).Name);
                    case HandleKind.MemberReference: return md.GetString(md.GetMemberReference((MemberReferenceHandle)h).Name);
                }
            }
            catch { }
            return null;
        }

        private static string UserString(MetadataReader md, int token)
        {
            try { return md.GetUserString(MetadataTokens.UserStringHandle(token & 0xFFFFFF)); } catch { return null; }
        }

        private static void Assign(PluginInfo res, string member, string value)
        {
            if (member == null || value == null) return;
            if (member.Contains("ModGuid")) res.Guid ??= value;
            else if (member == "<Name>k__BackingField" || member == "set_Name" || member == "Name") res.Name ??= value;
            else if (member.Contains("Version") && !member.Contains("Spt") && !member.Contains("SPT")) res.Version ??= value;
        }

        private static void ScanAssignments(MetadataReader md, byte[] il, PluginInfo res)
        {
            string last = null;
            for (int i = 0; i + 4 < il.Length; i++)
            {
                byte op = il[i];
                int tok = BitConverter.ToInt32(il, i + 1);
                byte table = (byte)(tok >> 24);
                if (op == 0x72 && table == 0x70) { last = UserString(md, tok); i += 4; continue; }          // ldstr
                if ((op == 0x7D || op == 0x28 || op == 0x6F) && (table == 0x04 || table == 0x06 || table == 0x0A)) // stfld / call / callvirt
                {
                    var name = Member(md, tok);
                    if (name != null && (name.Contains("ModGuid") || name.Contains("Name") || name.Contains("Version")) && last != null && !name.Contains(".ctor"))
                        Assign(res, name, last);
                    if (op == 0x7D || (name != null && name.StartsWith("set_"))) last = null; // any store uses up the string
                    i += 4;
                }
            }
        }

        private static void ScanGetter(MetadataReader md, byte[] il, string prop, PluginInfo res)
        {
            for (int i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != 0x72) continue;
                int tok = BitConverter.ToInt32(il, i + 1);
                if ((tok >> 24) != 0x70) continue;
                Assign(res, prop, UserString(md, tok));
                return;
            }
        }
    }
}
