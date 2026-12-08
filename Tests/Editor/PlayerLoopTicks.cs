using NUnit.Framework;
using UnityEditor;

namespace Toaba.Tests
{
    // Edit Mode runs the player loop only when something asks for it, so a frame await such as
    // Awaitable.NextFrameAsync can wait minutes. A game runs it every frame, and so do the tests.
    [SetUpFixture]
    public class PlayerLoopTicks
    {
        [OneTimeSetUp]
        public void Start() => EditorApplication.update += EditorApplication.QueuePlayerLoopUpdate;

        [OneTimeTearDown]
        public void Stop() => EditorApplication.update -= EditorApplication.QueuePlayerLoopUpdate;
    }
}
