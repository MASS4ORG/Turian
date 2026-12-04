using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using MASS4.Bricks;

namespace Turian.Editor.Core;

// Client-only content can be a codec or another optional feature, rather than a window host.
static class RuntimeHostMetadata
{
    internal static bool ProvidesHost(ResolvedPackage brick) =>
        BrickAssemblies.RuntimeAssemblies(brick).Any(HasHostAttribute) || SourceDeclaresHost(brick);

    // A compiled runtime assembly that carries the host attribute in its metadata.
    static bool HasHostAttribute(string path)
    {
        using var input = File.OpenRead(path);
        using var pe = new PEReader(input);
        if (!pe.HasMetadata)
        {
            return false;
        }

        var metadata = pe.GetMetadataReader();
        return metadata.GetAssemblyDefinition().GetCustomAttributes()
            .Select(handle => metadata.GetCustomAttribute(handle))
            .Any(attribute => IsHostAttribute(metadata, attribute));
    }

    static bool IsHostAttribute(MetadataReader metadata, CustomAttribute attribute)
    {
        if (attribute.Constructor.Kind != HandleKind.MemberReference)
        {
            return false;
        }

        var parent = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
        if (parent.Kind != HandleKind.TypeReference)
        {
            return false;
        }

        var type = metadata.GetTypeReference((TypeReferenceHandle)parent);
        return metadata.GetString(type.Namespace) == "Turian.Engine.Core"
            && metadata.GetString(type.Name) is "ClientRuntimeHostAttribute" or "GamePlayerAttribute";
    }

    // Source files whose assembly attributes name the host attribute, for bricks whose runtime is not compiled yet.
    static bool SourceDeclaresHost(ResolvedPackage brick)
    {
        var roots = BrickLayout.PathsOf(brick.RootPath, brick.Manifest, "source")
            .Prepend(Path.Combine(brick.RootPath, "Runtime")).Distinct(StringComparer.Ordinal);
        return roots.Where(Directory.Exists).Any(root => Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(root, path))
            .Any(path => DeclaresHostAttribute(File.ReadAllText(path))));
    }

    static bool IsBuildOutput(string root, string path) =>
        Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).Any(static part => part is "bin" or "obj");

    static bool DeclaresHostAttribute(string source)
    {
        var syntax = CSharpSyntaxTree.ParseText(source).GetCompilationUnitRoot();
        return syntax.AttributeLists
            .Where(static list => list.Target?.Identifier.ValueText == "assembly")
            .SelectMany(static list => list.Attributes)
            .Select(static attribute => attribute.Name switch
            {
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                _ => string.Empty,
            })
            .Any(static name => name is "ClientRuntimeHost" or "ClientRuntimeHostAttribute" or "GamePlayer" or "GamePlayerAttribute");
    }
}
