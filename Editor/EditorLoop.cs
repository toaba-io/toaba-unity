using System;
using System.Threading.Tasks;
using UnityEditor;

namespace Toaba.Editor
{
    /// <summary>
    /// Keeps the player loop running while a request to Toaba awaits: Edit Mode runs it only when
    /// something asks for it, and requests need it.
    /// </summary>
    internal static class EditorLoop
    {
        public static async Task<T> RunAsync<T>(Func<Task<T>> work)
        {
            EditorApplication.update += EditorApplication.QueuePlayerLoopUpdate;
            try
            {
                return await work();
            }
            finally
            {
                EditorApplication.update -= EditorApplication.QueuePlayerLoopUpdate;
            }
        }
    }
}
