using NUnit.Framework;
using Toaba.Editor;

namespace Toaba.Tests
{
    public class WindowStartupTests
    {
        [TestCase(false, true, false, ExpectedResult = true, TestName = "The window opens on the first load of an editor session")]
        [TestCase(true, true, false, ExpectedResult = false, TestName = "A domain reload leaves the window as it is")]
        [TestCase(false, false, false, ExpectedResult = false, TestName = "The window stays closed when the person turned it off")]
        [TestCase(false, true, true, ExpectedResult = false, TestName = "The window stays closed in batchmode")]
        public bool Opens(bool startedThisSession, bool showAtStartup, bool batchMode) =>
            WindowStartup.Opens(startedThisSession, showAtStartup, batchMode);
    }
}
