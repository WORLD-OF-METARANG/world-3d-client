using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace Network_A.Avatar.Tests
{
    public class WebGLServiceWorkerHardeningTests
    {
        static string ProjectRoot
        {
            get { return Path.GetFullPath(Path.Combine(Application.dataPath, "..")); }
        }

        static string Normalize(string text)
        {
            return (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        }

        [Test]
        public void BuildOutputAndProjectTemplate_AreHardenedAndIdentical()
        {
            string buildWorkerPath = Path.Combine(ProjectRoot, "build", "ServiceWorker.js");
            string templatePath = Path.Combine(ProjectRoot, "Assets", "Editor", "WebGL", "ServiceWorker.js.txt");

            Assert.IsTrue(File.Exists(buildWorkerPath), "build/ServiceWorker.js must exist: " + buildWorkerPath);
            Assert.IsTrue(File.Exists(templatePath), "canonical Service Worker template must exist: " + templatePath);

            string buildWorker = Normalize(File.ReadAllText(buildWorkerPath));
            string template = Normalize(File.ReadAllText(templatePath));
            Assert.AreEqual(template, buildWorker,
                "build/ServiceWorker.js must stay identical to Assets/Editor/WebGL/ServiceWorker.js.txt");

            StringAssert.Contains("e.request.method !== 'GET'", buildWorker,
                "Service Worker must exclude non-GET requests");
            StringAssert.Contains("url.protocol !== 'http:'", buildWorker,
                "Service Worker must skip unsupported URL schemes");
            StringAssert.Contains("url.origin !== self.location.origin", buildWorker,
                "Service Worker must leave cross-origin (CORS) requests to the browser");
            StringAssert.Contains("STORAGE_PATH_PREFIX = \"/model3d-storage/\"", buildWorker,
                "Service Worker must cache same-origin /model3d-storage/ GET requests");
            StringAssert.Contains("response.status === 200", buildWorker,
                "Service Worker must not cache failed/partial responses");
            StringAssert.Contains("response.type !== 'opaque'", buildWorker,
                "Service Worker must not cache opaque responses");
            StringAssert.Contains("Response.error()", buildWorker,
                "Service Worker must handle failed network requests safely");
            StringAssert.Contains("Cache put failed", buildWorker,
                "Service Worker must swallow cache.put failures");
        }

        [Test]
        public void WebGLPostBuild_OverwritesGeneratedServiceWorkerFromCanonicalTemplate()
        {
            string postBuildPath = Path.Combine(
                ProjectRoot, "Assets", "Editor", "WebGLStorageProxyServiceWorkerPostBuild.cs");
            Assert.IsTrue(File.Exists(postBuildPath), "post-build hook must exist: " + postBuildPath);

            string source = File.ReadAllText(postBuildPath);
            StringAssert.Contains("Editor/WebGL/ServiceWorker.js.txt", source);
            StringAssert.Contains("ServiceWorker.js", source);
            StringAssert.Contains("BuildTarget.WebGL", source);
        }
    }
}
