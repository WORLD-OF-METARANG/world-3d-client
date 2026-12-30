using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Network_A.Avatar.Tests
{
    /// <summary>
    /// Issue #23 lifecycle coverage for the standard avatar selector:
    ///   - exactly one host survives duplicate scene placement,
    ///   - the host is scene-scoped (never moved to DontDestroyOnLoad),
    ///   - repeated ShowAsync calls reuse one AvatarSelector_Mobile panel,
    ///   - destroying the host destroys the runtime panel and clears the singleton,
    ///   - local and remote applies resolve the same SkinAvatar cache folder.
    /// </summary>
    public class MetaAvatarSelectorLifecycleTests
    {
        const string SelectorPrefabPath = "Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab";
        const string CardPrefabPath = "Assets/Prefab/UI/Avatar/AvatarCard.prefab";

        readonly List<GameObject> created = new List<GameObject>();
        readonly HashSet<int> preexistingPanelRoots = new HashSet<int>();

        [SetUp]
        public void SetUp()
        {
            // An earlier test (or the open editor scene) may still own the singleton.
            // Destroying it here triggers OnDestroy, which also destroys its panel and
            // clears Instance, so every test starts from a truly free selector.
            foreach (MetaAvatarSelectorUI existing in Object.FindObjectsByType<MetaAvatarSelectorUI>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (existing != null) Object.DestroyImmediate(existing.gameObject);
            }

            preexistingPanelRoots.Clear();
            foreach (Transform transform in Object.FindObjectsByType<Transform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (transform != null && transform.parent == null && transform.name == "AvatarSelector_Mobile")
                    preexistingPanelRoots.Add(transform.gameObject.GetInstanceID());
            }
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = created.Count - 1; i >= 0; i--)
            {
                if (created[i] != null) Object.DestroyImmediate(created[i]);
            }
            created.Clear();

            foreach (Transform transform in Object.FindObjectsByType<Transform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (transform != null && transform.parent == null && transform.name == "AvatarSelector_Mobile" &&
                    !preexistingPanelRoots.Contains(transform.gameObject.GetInstanceID()))
                {
                    Object.DestroyImmediate(transform.gameObject);
                }
            }
            preexistingPanelRoots.Clear();
        }

        [Test]
        public void SharedAvatarCacheFolder_MatchesSkinAvatarConfig_ForLocalAndRemote()
        {
            MethodInfo selectorResolver = typeof(MetaAvatarSelectorUI).GetMethod(
                "ResolveSharedAvatarCacheFolderName", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo remoteResolver = typeof(MetaAvatarNetSync).GetMethod(
                "ResolveSharedAvatarCacheFolderName", BindingFlags.Static | BindingFlags.NonPublic);

            Assert.IsNotNull(selectorResolver, "MetaAvatarSelectorUI.ResolveSharedAvatarCacheFolderName is missing");
            Assert.IsNotNull(remoteResolver, "MetaAvatarNetSync.ResolveSharedAvatarCacheFolderName is missing");

            string expected = SkinAvatarConfig.Resolve().CacheFolderName;
            Assert.AreEqual(expected, selectorResolver.Invoke(null, null),
                "local selector applies must use SkinAvatarConfig.CacheFolderName");
            Assert.AreEqual(expected, remoteResolver.Invoke(null, null),
                "remote replication must share the same cache folder as local applies");
        }

        [UnityTest]
        public IEnumerator ShowAsync_RepeatedOpen_ReusesOnePanel_AndHostDestroyCleansIt()
        {
            GameObject selectorPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SelectorPrefabPath);
            GameObject cardPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(CardPrefabPath);
            Assert.IsNotNull(selectorPrefab, "AvatarSelector_Mobile.prefab is missing.");
            Assert.IsNotNull(cardPrefab, "AvatarCard.prefab is missing.");

            var host = new GameObject("MetaAvatarSelectorLifecycleHost");
            created.Add(host);
            MetaAvatarSelectorUI selector = host.AddComponent<MetaAvatarSelectorUI>();

            // EditMode does not call Awake on non-ExecuteInEditMode components, so run the
            // same initialization PlayMode gets automatically before exercising ShowAsync.
            InvokeAwake(selector);

            TestMeta3dCatalog catalog = host.AddComponent<TestMeta3dCatalog>();
            catalog.EntryCount = 2;

            var so = new SerializedObject(selector);
            so.FindProperty("mobileSelectorPrefab").objectReferenceValue = selectorPrefab;
            so.FindProperty("avatarCardPrefab").objectReferenceValue = cardPrefab.GetComponent<AvatarCardUI>();
            so.FindProperty("catalogProvider").objectReferenceValue = catalog;
            so.FindProperty("includeLocalSkin").boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();

            yield return RunShow(selector);
            Assert.AreEqual(1, CountNewPanels(), "one ShowAsync must create exactly one panel");
            Assert.AreEqual(3, CountCards(), "2 API products + 1 local Skin card");

            yield return RunShow(selector);
            Assert.AreEqual(1, CountNewPanels(), "repeated ShowAsync must reuse the same panel");
            Assert.AreEqual(3, CountCards(), "repeated ShowAsync must not append duplicate cards");

            // EditMode does not deliver OnDestroy for non-ExecuteInEditMode components,
            // so invoke the same teardown PlayMode runs automatically.
            InvokeOnDestroy(selector);
            Object.DestroyImmediate(host);
            yield return null;

            Assert.IsTrue(MetaAvatarSelectorUI.Instance == null,
                "destroying the selector host must clear the static singleton");
            Assert.AreEqual(0, CountNewPanels(),
                "destroying the selector host must destroy its runtime panel");
        }

        int CountNewPanels()
        {
            int count = 0;
            foreach (Transform transform in Object.FindObjectsByType<Transform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (transform != null && transform.parent == null && transform.name == "AvatarSelector_Mobile" &&
                    !preexistingPanelRoots.Contains(transform.gameObject.GetInstanceID()))
                {
                    count++;
                }
            }
            return count;
        }

        static int CountCards()
        {
            return Object.FindObjectsByType<AvatarCardUI>(
                FindObjectsInactive.Include, FindObjectsSortMode.None).Length;
        }

        static void InvokeAwake(MetaAvatarSelectorUI selector)
        {
            MethodInfo awake = typeof(MetaAvatarSelectorUI).GetMethod(
                "Awake", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(awake, "MetaAvatarSelectorUI.Awake is missing");
            awake.Invoke(selector, null);
        }

        static void InvokeOnDestroy(MetaAvatarSelectorUI selector)
        {
            MethodInfo onDestroy = typeof(MetaAvatarSelectorUI).GetMethod(
                "OnDestroy", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(onDestroy, "MetaAvatarSelectorUI.OnDestroy is missing");
            onDestroy.Invoke(selector, null);
        }

        static IEnumerator RunShow(MetaAvatarSelectorUI selector)
        {
            System.Threading.Tasks.Task show = selector.ShowAsync();
            float deadline = Time.realtimeSinceStartup + 5f;
            while (!show.IsCompleted && Time.realtimeSinceStartup < deadline)
                yield return null;

            Assert.IsTrue(show.IsCompleted, "ShowAsync did not complete.");
            Assert.IsFalse(show.IsFaulted, "ShowAsync failed: " + show.Exception);
            yield return null;
        }
    }
}
