using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Network_A.Avatar.Tests
{
    /// <summary>
    /// PlayMode regression coverage for the Issue #23 duplicate-selector root cause:
    /// duplicate hosts collapse to one, the survivor stays scene-scoped, repeated opens
    /// reuse exactly one AvatarSelector_Mobile panel, and destroying the host cleans up.
    ///
    /// This assembly cannot reference Assembly-CSharp (predefined assemblies are not
    /// referenceable from asmdefs), so it uses the same reflection-only approach as the
    /// existing PlayMode probes for the production types.
    /// </summary>
    public class MetaAvatarSelectorLifecyclePlayModeTests
    {
        const string SelectorPrefabPath = "Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab";
        const string CardPrefabPath = "Assets/Prefab/UI/Avatar/AvatarCard.prefab";

        readonly List<GameObject> created = new List<GameObject>();
        Type selectorType;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            selectorType = FindType("Network_A.Avatar.MetaAvatarSelectorUI");
            Assert.IsNotNull(selectorType, "MetaAvatarSelectorUI must exist in Assembly-CSharp");

            foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (behaviour != null && selectorType.IsInstanceOfType(behaviour))
                    Object.Destroy(behaviour.gameObject);
            }
            foreach (Transform transform in Object.FindObjectsByType<Transform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (transform != null && transform.parent == null && transform.name == "AvatarSelector_Mobile")
                    Object.Destroy(transform.gameObject);
            }

            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            for (int i = created.Count - 1; i >= 0; i--)
            {
                if (created[i] != null) Object.Destroy(created[i]);
            }
            created.Clear();
            yield return null;
        }

        [UnityTest]
        public IEnumerator DuplicateHosts_ReuseOnePanel_AndAreNotPersistent()
        {
            GameObject selectorPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SelectorPrefabPath);
            GameObject cardPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(CardPrefabPath);
            Assert.IsNotNull(selectorPrefab, "AvatarSelector_Mobile.prefab is missing.");
            Assert.IsNotNull(cardPrefab, "AvatarCard.prefab is missing.");

            var firstHost = new GameObject("SelectorPlayModeFirst");
            created.Add(firstHost);
            Component selector = firstHost.AddComponent(selectorType);
            SetReference(selector, "mobileSelectorPrefab", selectorPrefab);
            SetReference(selector, "avatarCardPrefab", cardPrefab.GetComponent("AvatarCardUI") as Component);
            SetBool(selector, "includeLocalSkin", true);

            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex(
                @"^\[MetaAvatarSelectorUI\] Duplicate selector host '.+' destroyed; the live instance is '.+'\.$"));

            var secondHost = new GameObject("SelectorPlayModeSecond");
            created.Add(secondHost);
            secondHost.AddComponent(selectorType);

            for (int i = 0; i < 10 && secondHost != null; i++) yield return null;

            Assert.IsTrue(secondHost == null, "the duplicate selector host must be destroyed");
            Assert.AreSame(selector, GetInstance(selectorType));
            Assert.AreNotEqual("DontDestroyOnLoad", firstHost.scene.name,
                "the selector must not survive scene loads via DontDestroyOnLoad");

            yield return RunShowAsync(selector);
            Assert.AreEqual(1, CountPanels(), "one ShowAsync must create exactly one panel");
            Assert.AreEqual(1, CountComponents("AvatarCardUI"),
                "without a catalog the selector must render exactly the local Skin card");

            yield return RunShowAsync(selector);
            Assert.AreEqual(1, CountPanels(), "repeated ShowAsync must reuse the same panel");
            Assert.AreEqual(1, CountComponents("AvatarCardUI"),
                "repeated ShowAsync must not append duplicate cards");

            Object.Destroy(firstHost);
            for (int i = 0; i < 10 && (GetInstance(selectorType) != null || CountPanels() != 0); i++)
                yield return null;

            Assert.IsTrue(GetInstance(selectorType) == null,
                "destroying the host must clear the singleton");
            Assert.AreEqual(0, CountPanels(),
                "destroying the host must destroy the runtime panel");
        }

        static IEnumerator RunShowAsync(Component selector)
        {
            MethodInfo showAsync = selector.GetType().GetMethod(
                "ShowAsync", BindingFlags.Instance | BindingFlags.Public);
            Assert.IsNotNull(showAsync, "MetaAvatarSelectorUI.ShowAsync is missing");

            var task = (Task)showAsync.Invoke(selector, new object[] { null, true });
            float deadline = Time.realtimeSinceStartup + 5f;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline)
                yield return null;

            Assert.IsTrue(task.IsCompleted, "ShowAsync did not complete.");
            Assert.IsFalse(task.IsFaulted, "ShowAsync failed: " + task.Exception);
            yield return null;
        }

        static Type FindType(string fullName)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type = assembly.GetType(fullName, false);
                if (type != null) return type;
            }
            return null;
        }

        static object GetInstance(Type selectorType)
        {
            PropertyInfo instance = selectorType.GetProperty(
                "Instance", BindingFlags.Static | BindingFlags.Public);
            Assert.IsNotNull(instance, "MetaAvatarSelectorUI.Instance is missing");
            return instance.GetValue(null);
        }

        static void SetReference(Component target, string fieldName, Object value)
        {
            var so = new SerializedObject(target);
            SerializedProperty property = so.FindProperty(fieldName);
            Assert.IsNotNull(property, "Missing serialized field: " + fieldName);
            property.objectReferenceValue = value;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static void SetBool(Component target, string fieldName, bool value)
        {
            var so = new SerializedObject(target);
            SerializedProperty property = so.FindProperty(fieldName);
            Assert.IsNotNull(property, "Missing serialized field: " + fieldName);
            property.boolValue = value;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static int CountPanels()
        {
            int count = 0;
            foreach (Transform transform in Object.FindObjectsByType<Transform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (transform != null && transform.parent == null && transform.name == "AvatarSelector_Mobile")
                    count++;
            }
            return count;
        }

        static int CountComponents(string typeName)
        {
            int count = 0;
            foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (behaviour != null && behaviour.GetType().Name == typeName) count++;
            }
            return count;
        }
    }
}
