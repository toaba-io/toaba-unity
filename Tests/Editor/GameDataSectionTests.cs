using System;
using NUnit.Framework;
using Toaba.Editor;

namespace Toaba.Tests
{
    public class GameDataSectionTests
    {
        [Test]
        public void A_deploy_time_reads_as_how_long_ago_it_was()
        {
            var elapsed = new[]
            {
                TimeSpan.FromSeconds(-5), TimeSpan.FromSeconds(40), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(59),
                TimeSpan.FromHours(3), TimeSpan.FromHours(30), TimeSpan.FromDays(4),
            };

            Assert.That(Array.ConvertAll(elapsed, GameDataSection.Ago), Is.EqualTo(new[]
            {
                "just now", "just now", "5 min ago", "59 min ago", "3 h ago", "1 day ago", "4 days ago",
            }));
        }
    }
}
