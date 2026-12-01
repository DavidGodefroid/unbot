using NUnit.Framework;
using UnityEditor;

namespace Game.App.Tests
{
    public sealed class BuildSettingsEditModeTests
    {
        [Test]
        public void MainSceneIsTheFirstBuildScene()
        {
            var scenes = EditorBuildSettings.scenes;
            Assert.IsNotEmpty(scenes);
            Assert.AreEqual("Assets/Game/App/Scenes/Main.unity", scenes[0].path);
            Assert.IsTrue(scenes[0].enabled);
        }

        [Test]
        public void MainSceneReferencesAppBootstrap()
        {
            var script = AssetDatabase.FindAssets("t:MonoScript AppBootstrap", new[] { "Assets/Game/App" });
            Assert.AreEqual(1, script.Length);
            var dependencies = AssetDatabase.GetDependencies("Assets/Game/App/Scenes/Main.unity", false);
            CollectionAssert.Contains(dependencies, AssetDatabase.GUIDToAssetPath(script[0]));
        }
    }
}
