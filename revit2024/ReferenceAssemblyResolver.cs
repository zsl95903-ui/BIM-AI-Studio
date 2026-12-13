using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace BimBatch2024;

internal static class ReferenceAssemblyResolver
{
    private static readonly HashSet<string> Dependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ACadSharp", "Microsoft.Bcl.AsyncInterfaces", "System.Buffers", "System.Memory", "System.Numerics.Vectors",
        "System.Runtime.CompilerServices.Unsafe", "System.Text.Encodings.Web", "System.Text.Json",
        "System.Threading.Tasks.Extensions", "System.ValueTuple"
    };

    internal static void Attach(string directory)
    {
        var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            var requester = e.RequestingAssembly;
            // The CLR can omit the requesting assembly for a failed strong-name bind.
            if (requester != null && (requester.IsDynamic ||
                !requester.Location.StartsWith(root, StringComparison.OrdinalIgnoreCase))) return null;
            var wanted = new AssemblyName(e.Name);
            if (!Dependencies.Contains(wanted.Name)) return null;
            var file = Path.Combine(root, wanted.Name + ".dll");
            if (!File.Exists(file)) return null;
            var provided = AssemblyName.GetAssemblyName(file);
            if (provided.Version < wanted.Version ||
                !(wanted.GetPublicKeyToken() ?? Array.Empty<byte>()).SequenceEqual(provided.GetPublicKeyToken() ?? Array.Empty<byte>()))
                return null;
            return Assembly.LoadFrom(file);
        };
    }
}
