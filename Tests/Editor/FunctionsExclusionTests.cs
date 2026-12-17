using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Toaba.Editor;
using UnityEditor;
using UnityEditor.Compilation;

namespace Toaba.Tests
{
    public class FunctionsExclusionTests
    {
        const string Folder = "Assets/Functions";

        [TearDown]
        public void TearDown() => AssetDatabase.DeleteAsset(Folder);

        [Test]
        public void Unity_compiles_nothing_of_a_created_project()
        {
            FunctionsProject.Create(Directory.GetCurrentDirectory());
            AssetDatabase.Refresh();

            Assert.That(CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName("Functions"), Is.EqualTo(Folder + "/Functions.asmdef"));
            var assemblies = new[] { AssembliesType.Editor, AssembliesType.Player }.SelectMany(CompilationPipeline.GetAssemblies).ToList();
            Assert.That(assemblies.Select(assembly => assembly.name), Does.Not.Contain("Functions"));
            Assert.That(assemblies.SelectMany(assembly => assembly.sourceFiles).Where(file => file.StartsWith(Folder + "/", StringComparison.Ordinal)), Is.Empty);
        }
    }
}
