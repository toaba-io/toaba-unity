using System;
using UnityEngine.Scripting;

namespace Toaba.Http
{
    /// <summary>One page of a list. An empty token ends the list.</summary>
    [Preserve]
    internal sealed class Page<T>
    {
        public T[] Data = Array.Empty<T>();
        public string NextPageToken;
    }
}
