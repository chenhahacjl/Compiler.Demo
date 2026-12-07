using System.Collections.Generic;

namespace Cocoa.IlMetadata
{
    /// <summary>StandAloneSig 引用（局部变量签名等）。</summary>
    public interface IlRefIssuer
    {
        IlAssemblyRef DefineAssemblyRef(string name, Version version, byte[] publicKeyOrToken, string? culture, uint flags);
        IlTypeRef DefineTypeRef(IlAssemblyRef? scope, string? namespaceName, string name);

        /// <summary>B9：嵌套类型 TypeRef（ResolutionScope=外层 TypeRef）。</summary>
        IlTypeRef DefineNestedTypeRef(IlTypeRef enclosingType, string name);
    }
}
