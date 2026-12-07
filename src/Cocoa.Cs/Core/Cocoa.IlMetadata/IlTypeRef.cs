using System.Collections.Generic;

namespace Cocoa.IlMetadata
{
    /// <summary>TypeRef：对另一个程序集/模块中类型的引用。</summary>
    public sealed class IlTypeRef : IlReference
    {
        public IlTypeRef(string? namespaceName, string name, IlAssemblyRef? scope)
        {
            Namespace = namespaceName ?? "";
            Name = name;
            Scope = scope;
        }

        /// <summary>B9：嵌套类型引用——ResolutionScope 指向外层 TypeRef（ECMA-335 tag 3）。</summary>
        public IlTypeRef(IlTypeRef enclosingType, string name)
        {
            Namespace = "";
            Name = name;
            TypeScope = enclosingType;
        }

        public string Namespace { get; }
        public string Name { get; }

        /// <summary>程序集级 ResolutionScope（顶层类型）。</summary>
        public IlAssemblyRef? Scope { get; }

        /// <summary>嵌套类型的外层 TypeRef；null 表示程序集级引用。</summary>
        public IlTypeRef? TypeScope { get; }

        public bool IsNested => TypeScope != null;

        public string FullName => TypeScope != null
            ? TypeScope.FullName + "." + Name
            : (Namespace.Length == 0 ? Name : Namespace + "." + Name);

        public override bool Equals(object? obj) =>
            obj is IlTypeRef other && other.Namespace == Namespace && other.Name == Name &&
            Equals(other.Scope, Scope) && Equals(other.TypeScope, TypeScope);

        public override int GetHashCode() => System.HashCode.Combine(Namespace, Name, Scope, TypeScope);
    }
}
