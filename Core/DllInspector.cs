// ModStash 3.8.12
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System;

namespace SptModManager.Core;

public static class DllInspector
{
	public static DllInfo Inspect(string path)
	{
		DllInfo dllInfo = new DllInfo();
		try
		{
			using FileStream peStream = File.OpenRead(path);
			using PEReader pEReader = new PEReader((Stream)peStream);
			if (!pEReader.HasMetadata)
			{
				return dllInfo;
			}
			MetadataReader metadataReader = pEReader.GetMetadataReader();
			dllInfo.Kind = DllKind.Library;
			if (metadataReader.IsAssembly)
			{
				AssemblyDefinition assemblyDefinition = metadataReader.GetAssemblyDefinition();
				dllInfo.AssemblyName = metadataReader.GetString(assemblyDefinition.Name);
				dllInfo.AssemblyVersion = assemblyDefinition.Version.ToString();
			}
			foreach (AssemblyReferenceHandle assemblyReference in metadataReader.AssemblyReferences)
			{
				dllInfo.References.Add(metadataReader.GetString(metadataReader.GetAssemblyReference(assemblyReference).Name));
			}
			bool flag = dllInfo.References.Any((string r) => r.Equals("BepInEx", StringComparison.OrdinalIgnoreCase));
			bool flag2 = dllInfo.References.Any((string r) => r.StartsWith("Mono.Cecil", StringComparison.OrdinalIgnoreCase));
			bool flag3 = dllInfo.References.Any((string r) => r.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase));
			foreach (TypeDefinitionHandle typeDefinition in metadataReader.TypeDefinitions)
			{
				foreach (CustomAttributeHandle customAttribute2 in metadataReader.GetTypeDefinition(typeDefinition).GetCustomAttributes())
				{
					CustomAttribute customAttribute = metadataReader.GetCustomAttribute(customAttribute2);
					string text = AttributeName(metadataReader, customAttribute);
					if (text == "BepInDependency")
					{
						DependencyInfo d = ReadDependency(metadataReader, customAttribute);
						if (d != null && !dllInfo.Dependencies.Any((DependencyInfo x) => x.Guid == d.Guid))
						{
							dllInfo.Dependencies.Add(d);
						}
					}
					else if (text == "BepInIncompatibility")
					{
						BlobReader blob = metadataReader.GetBlobReader(customAttribute.Value);
						string other = (blob.ReadUInt16() == 1) ? blob.ReadSerializedString() : null;
						if (!string.IsNullOrEmpty(other))
						{
							dllInfo.Incompatible.Add(other);
						}
					}
					else if (!(text != "BepInPlugin"))
					{
						PluginInfo pluginInfo = ReadThreeStrings(metadataReader, customAttribute);
						if (pluginInfo != null)
						{
							dllInfo.Plugins.Add(pluginInfo);
						}
					}
				}
			}
			HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
			foreach (TypeDefinitionHandle typeDefinition2 in metadataReader.TypeDefinitions)
			{
				string text2 = metadataReader.GetString(metadataReader.GetTypeDefinition(typeDefinition2).Namespace);
				if (!string.IsNullOrEmpty(text2) && !text2.StartsWith("System") && !text2.StartsWith("Microsoft") && !text2.StartsWith("<"))
				{
					string[] array = text2.Split('.');
					hashSet.Add((array.Length > 1) ? (array[0] + "." + array[1]) : array[0]);
				}
			}
			dllInfo.Namespaces = hashSet.Take(40).ToList();
			if (dllInfo.Plugins.Count > 0)
			{
				dllInfo.Kind = DllKind.ClientPlugin;
			}
			else if (flag3)
			{
				dllInfo.Kind = DllKind.ServerMod;
				dllInfo.Server = ReadServerMetadata(metadataReader, pEReader);
				if (dllInfo.Server == null && !HasType(metadataReader, "AbstractModMetadata") && !dllInfo.References.Any((string r) => r.Equals("SPTarkov.DI", StringComparison.OrdinalIgnoreCase)))
				{
					dllInfo.Kind = DllKind.Library;
				}
			}
			else if (flag2 && HasMethod(metadataReader, "get_TargetDLLs") && HasMethod(metadataReader, "Patch"))
			{
				dllInfo.Kind = DllKind.Patcher;
			}
			else if (flag && HasMethod(metadataReader, "get_TargetDLLs"))
			{
				dllInfo.Kind = DllKind.Patcher;
			}
		}
		catch
		{
		}
		return dllInfo;
	}

	private static string AttributeName(MetadataReader md, CustomAttribute ca)
	{
		EntityHandle h;
		if (ca.Constructor.Kind == HandleKind.MemberReference)
		{
			h = md.GetMemberReference((MemberReferenceHandle)ca.Constructor).Parent;
		}
		else
		{
			if (ca.Constructor.Kind != HandleKind.MethodDefinition)
			{
				return null;
			}
			h = md.GetMethodDefinition((MethodDefinitionHandle)ca.Constructor).GetDeclaringType();
		}
		return TypeName(md, h);
	}

	private static string TypeName(MetadataReader md, EntityHandle h)
	{
		return h.Kind switch
		{
			HandleKind.TypeReference => md.GetString(md.GetTypeReference((TypeReferenceHandle)h).Name), 
			HandleKind.TypeDefinition => md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)h).Name), 
			_ => null, 
		};
	}

	private static PluginInfo ReadThreeStrings(MetadataReader md, CustomAttribute ca)
	{
		try
		{
			BlobReader blobReader = md.GetBlobReader(ca.Value);
			if (blobReader.ReadUInt16() != 1)
			{
				return null;
			}
			return new PluginInfo
			{
				Guid = blobReader.ReadSerializedString(),
				Name = blobReader.ReadSerializedString(),
				Version = blobReader.ReadSerializedString()
			};
		}
		catch
		{
			return null;
		}
	}

	private static DependencyInfo ReadDependency(MetadataReader md, CustomAttribute ca)
	{
		try
		{
			bool flag = false;
			if (ca.Constructor.Kind == HandleKind.MemberReference)
			{
				BlobReader blobReader = md.GetBlobReader(md.GetMemberReference((MemberReferenceHandle)ca.Constructor).Signature);
				blobReader.ReadSignatureHeader();
				int num = blobReader.ReadCompressedInteger();
				blobReader.ReadSignatureTypeCode();
				if (num >= 2)
				{
					blobReader.ReadSignatureTypeCode();
					flag = blobReader.ReadSignatureTypeCode() == SignatureTypeCode.String;
				}
				else if (num == 1)
				{
					return null;
				}
			}
			BlobReader blobReader2 = md.GetBlobReader(ca.Value);
			if (blobReader2.ReadUInt16() != 1)
			{
				return null;
			}
			DependencyInfo dependencyInfo = new DependencyInfo
			{
				Guid = blobReader2.ReadSerializedString(),
				Hard = true
			};
			if (flag)
			{
				dependencyInfo.VersionRange = blobReader2.ReadSerializedString();
			}
			else
			{
				dependencyInfo.Hard = (blobReader2.ReadInt32() & 2) == 0;
			}
			return string.IsNullOrEmpty(dependencyInfo.Guid) ? null : dependencyInfo;
		}
		catch
		{
			return null;
		}
	}

	private static bool HasMethod(MetadataReader md, string name)
	{
		return md.MethodDefinitions.Any((MethodDefinitionHandle h) => md.GetString(md.GetMethodDefinition(h).Name) == name);
	}

	private static bool HasType(MetadataReader md, string baseName)
	{
		return md.TypeDefinitions.Any((TypeDefinitionHandle h) =>
		{
			TypeDefinition typeDefinition = md.GetTypeDefinition(h);
			return !typeDefinition.BaseType.IsNil && TypeName(md, typeDefinition.BaseType) == baseName;
		});
	}

	private static PluginInfo ReadServerMetadata(MetadataReader md, PEReader pe)
	{
		foreach (TypeDefinitionHandle typeDefinition2 in md.TypeDefinitions)
		{
			TypeDefinition typeDefinition = md.GetTypeDefinition(typeDefinition2);
			bool flag = !typeDefinition.BaseType.IsNil && TypeName(md, typeDefinition.BaseType) == "AbstractModMetadata";
			if (!flag)
			{
				foreach (FieldDefinitionHandle field in typeDefinition.GetFields())
				{
					if (md.GetString(md.GetFieldDefinition(field).Name) == "<ModGuid>k__BackingField")
					{
						flag = true;
						break;
					}
				}
			}
			if (!flag)
			{
				continue;
			}
			PluginInfo pluginInfo = new PluginInfo();
			foreach (MethodDefinitionHandle method in typeDefinition.GetMethods())
			{
				MethodDefinition methodDefinition = md.GetMethodDefinition(method);
				if (methodDefinition.RelativeVirtualAddress != 0)
				{
					string text = md.GetString(methodDefinition.Name);
					byte[] iLBytes;
					try
					{
						iLBytes = pe.GetMethodBody(methodDefinition.RelativeVirtualAddress).GetILBytes();
					}
					catch
					{
						continue;
					}
					if (text == ".ctor")
					{
						ScanAssignments(md, iLBytes, pluginInfo);
					}
					else if (text.StartsWith("get_"))
					{
						ScanGetter(md, iLBytes, text.Substring(4), pluginInfo);
					}
				}
			}
			if (pluginInfo.Guid != null || pluginInfo.Name != null)
			{
				return pluginInfo;
			}
		}
		return null;
	}

	private static string Member(MetadataReader md, int token)
	{
		try
		{
			EntityHandle entityHandle = MetadataTokens.EntityHandle(token);
			switch (entityHandle.Kind)
			{
			case HandleKind.FieldDefinition:
				return md.GetString(md.GetFieldDefinition((FieldDefinitionHandle)entityHandle).Name);
			case HandleKind.MethodDefinition:
				return md.GetString(md.GetMethodDefinition((MethodDefinitionHandle)entityHandle).Name);
			case HandleKind.MemberReference:
				return md.GetString(md.GetMemberReference((MemberReferenceHandle)entityHandle).Name);
			}
		}
		catch
		{
		}
		return null;
	}

	private static string UserString(MetadataReader md, int token)
	{
		try
		{
			return md.GetUserString(MetadataTokens.UserStringHandle(token & 0xFFFFFF));
		}
		catch
		{
			return null;
		}
	}

	private static void Assign(PluginInfo res, string member, string value)
	{
		if (member == null || value == null)
		{
			return;
		}
		if (member.Contains("ModGuid"))
		{
			if (res.Guid == null)
			{
				res.Guid = value;
			}
			return;
		}
		switch (member)
		{
		case "<Name>k__BackingField":
		case "set_Name":
		case "Name":
			if (res.Name == null)
			{
				res.Name = value;
			}
			return;
		}
		if (member.Contains("SptVersion"))
		{
			if (res.SptRange == null)
			{
				res.SptRange = value;
			}
			return;
		}
		if (member.Contains("Version") && !member.Contains("Spt") && !member.Contains("SPT"))
		{
			if (res.Version == null)
			{
				res.Version = value;
			}
		}
	}

	private static void ScanAssignments(MetadataReader md, byte[] il, PluginInfo res)
	{
		string text = null;
		for (int i = 0; i + 4 < il.Length; i++)
		{
			byte b = il[i];
			int num = BitConverter.ToInt32(il, i + 1);
			byte b2 = (byte)(num >> 24);
			if (b == 114 && b2 == 112)
			{
				text = UserString(md, num);
				i += 4;
			}
			else if ((b == 125 || b == 40 || b == 111) && (b2 == 4 || b2 == 6 || b2 == 10))
			{
				string text2 = Member(md, num);
				if (text2 != null && (text2.Contains("ModGuid") || text2.Contains("Name") || text2.Contains("Version")) && text != null && !text2.Contains(".ctor"))
				{
					Assign(res, text2, text);
				}
				if (b == 125 || (text2 != null && text2.StartsWith("set_")))
				{
					text = null;
				}
				i += 4;
			}
		}
	}

	private static void ScanGetter(MetadataReader md, byte[] il, string prop, PluginInfo res)
	{
		for (int i = 0; i + 4 < il.Length; i++)
		{
			if (il[i] == 114)
			{
				int num = BitConverter.ToInt32(il, i + 1);
				if (num >> 24 == 112)
				{
					Assign(res, prop, UserString(md, num));
					break;
				}
			}
		}
	}
}

public class DependencyInfo
{
	public string Guid;

	public bool Hard;

	public string VersionRange;
}

public class DllInfo
{
	public DllKind Kind;

	public List<PluginInfo> Plugins = new List<PluginInfo>();

	public PluginInfo Server;

	public List<string> References = new List<string>();

	public List<DependencyInfo> Dependencies = new List<DependencyInfo>();

	public List<string> Namespaces = new List<string>();

	/// <summary>GUIDs of mods it refuses to run with.</summary>
	public List<string> Incompatible = new List<string>();

	public string AssemblyName;

	public string AssemblyVersion;
}

public enum DllKind
{
	NotManaged,
	Library,
	ClientPlugin,
	Patcher,
	ServerMod
}

public class PluginInfo
{
	public string Guid;

	public string Name;

	public string Version;

	/// <summary>SPT versions a server mod accepts.</summary>
	public string SptRange;
}
