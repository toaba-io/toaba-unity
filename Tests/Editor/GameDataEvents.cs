using System.Threading.Tasks;

namespace Toaba.Tests
{
    internal static class GameDataEvents
    {
        /// <summary>Completes at the next download made in the background.</summary>
        public static Task<bool> NextUpdate(GameDataService gameData)
        {
            var downloaded = new TaskCompletionSource<bool>();
            gameData.UpdateDownloaded += () => downloaded.TrySetResult(true);
            return downloaded.Task;
        }
    }
}
