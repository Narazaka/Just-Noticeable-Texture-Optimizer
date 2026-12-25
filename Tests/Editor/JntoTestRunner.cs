using System.Linq;
using System.Text;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace Narazaka.VRChat.Jnto.Tests.Editor
{
    /// <summary>EditMode テストを同期実行して結果を文字列で返す (外部ツールからの実行用)。</summary>
    public static class JntoTestRunner
    {
        public static string Run(string groupPattern)
        {
            var api = ScriptableObject.CreateInstance<TestRunnerApi>();
            var callbacks = new Callbacks();
            api.RegisterCallbacks(callbacks);
            try
            {
                api.Execute(new ExecutionSettings(new Filter
                {
                    testMode = TestMode.EditMode,
                    assemblyNames = new[] { typeof(JntoTestRunner).Assembly.GetName().Name },
                    groupNames = new[] { groupPattern },
                })
                { runSynchronously = true });
            }
            finally
            {
                api.UnregisterCallbacks(callbacks);
                Object.DestroyImmediate(api);
            }
            var r = callbacks.Finished;
            return r == null ? "no result" : $"{r.TestStatus} passed={r.PassCount} failed={r.FailCount} skipped={r.SkipCount} {r.Duration:F1}s\n{callbacks.Notes}";
        }

        class Callbacks : ICallbacks
        {
            public readonly StringBuilder Notes = new StringBuilder();
            public ITestResultAdaptor Finished;

            public void RunStarted(ITestAdaptor testsToRun) { }
            public void TestStarted(ITestAdaptor test) { }
            public void RunFinished(ITestResultAdaptor result) => Finished = result;

            public void TestFinished(ITestResultAdaptor result)
            {
                if (result.HasChildren) return;
                if (result.Duration > 3) Notes.AppendLine($"slow {result.Duration:F1}s {result.FullName}");
                if (result.TestStatus == TestStatus.Passed) return;
                var at = (result.StackTrace ?? "").Split('\n').FirstOrDefault(l => l.Contains(".cs:"));
                Notes.AppendLine($"{result.TestStatus} {result.FullName}: {result.Message} {at}");
            }
        }
    }
}
