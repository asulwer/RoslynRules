using FluentAssertions;
using RoslynRules.HotReload;
using RoslynRules.Json;
using RoslynRules.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace RoslynRules.Tests.HotReload
{
    public sealed class WorkflowReloaderTests : IDisposable
    {
        private static readonly RuleParameter Parameter = new("x", typeof(int));
        private readonly string _dir = Directory.CreateTempSubdirectory("roslynrules-reload-").FullName;
        private readonly string _file;

        public WorkflowReloaderTests() => _file = Path.Combine(_dir, "rules.json");

        public void Dispose() => Directory.Delete(_dir, recursive: true);

        private static string Json(params string[] expressions) => JsonRuleLoader.Serialize(new Workflow
        {
            Rules = expressions.Select(e => new Rule { Description = e, Expression = e }).ToList()
        });

        private WorkflowReloader Watch(Func<string, Workflow>? loader = null, int debounceMs = 50) => WorkflowReloader.Watch(
            _file, Parameter, loader ?? (path => JsonRuleLoader.LoadWorkflowFromFile(path)),
            debounce: TimeSpan.FromMilliseconds(debounceMs));

        /// <summary>A reloader that ignores file changes for the length of a test, for driving via ReloadNow.</summary>
        private WorkflowReloader Manual(Func<string, Workflow>? loader = null) => Watch(loader, debounceMs: 600_000);

        private static bool Run(WorkflowReloader reloader, int x) =>
            reloader.Current.Execute(new RuleParameter("x", typeof(int), x)).All(r => r.Success);

        private static async Task Until(Func<bool> condition, Func<string>? details = null)
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!condition())
            {
                (DateTime.UtcNow < deadline).Should().BeTrue("the expected change should happen in time; {0}", details?.Invoke() ?? "no details");
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }

        private WorkflowReloader WatchAndCheck(string file, int checkMs = 100) => WorkflowReloader.Watch(
            file, Parameter, path => JsonRuleLoader.LoadWorkflowFromFile(path), null, null,
            TimeSpan.FromMilliseconds(50), null, TimeSpan.FromMilliseconds(checkMs));

        [Fact]
        public async Task ReplacedFolder_IsNoticed_AndWatchedAgain()
        {
            var folder = Directory.CreateDirectory(Path.Combine(_dir, "rules")).FullName;
            var file = Path.Combine(folder, "rules.json");
            File.WriteAllText(file, Json("x > 10"));
            using var reloader = WatchAndCheck(file);

            // The watcher follows the old folder, so it reports nothing about the new one.
            Directory.Move(folder, folder + "-old");
            Directory.CreateDirectory(folder);
            File.WriteAllText(file, Json("x > 100"));
            await Until(() => !Run(reloader, 50));

            File.WriteAllText(file, Json("x > 1"));
            await Until(() => Run(reloader, 5));
        }

        [Fact]
        public async Task MissingFolder_IsReportedOnce_AndPickedUpWhenItIsBack()
        {
            var folder = Directory.CreateDirectory(Path.Combine(_dir, "rules")).FullName;
            var file = Path.Combine(folder, "rules.json");
            File.WriteAllText(file, Json("x > 10"));
            using var reloader = WatchAndCheck(file, checkMs: 30);
            var failures = 0;
            reloader.ReloadFailed += (_, _) => Interlocked.Increment(ref failures);

            Directory.Move(folder, folder + "-old");
            await Until(() => Volatile.Read(ref failures) > 0);
            await Task.Delay(600, TestContext.Current.CancellationToken);
            Volatile.Read(ref failures).Should().Be(1, "the same problem should not be reported on every check");
            Run(reloader, 50).Should().BeTrue("the last good version stays in use");

            Directory.Move(folder + "-old", folder);
            await Until(() => Volatile.Read(ref failures) == 1 && File.Exists(file));
            File.WriteAllText(file, Json("x > 100"));
            await Until(() => !Run(reloader, 50));
        }

        [Fact]
        public async Task StoppedWatcher_ChangeIsStillNoticed()
        {
            File.WriteAllText(_file, Json("x > 10"));
            using var reloader = WatchAndCheck(_file);
            Watcher(reloader).EnableRaisingEvents = false; // like a network drive that sends no notifications

            File.WriteAllText(_file, Json("x > 100"));

            await Until(() => !Run(reloader, 50));
            Watcher(reloader).EnableRaisingEvents.Should().BeTrue("a new watcher replaces the one that missed the change");
        }

        [Fact]
        public async Task WatcherError_StartsANewWatcher()
        {
            File.WriteAllText(_file, Json("x > 10"));
            using var reloader = WatchAndCheck(_file, checkMs: 600_000); // only the watcher can notice changes
            var broken = Watcher(reloader);

            broken.EnableRaisingEvents = false;
            typeof(FileSystemWatcher).GetMethod("OnError", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(broken, [new ErrorEventArgs(new InternalBufferOverflowException())]);
            await Until(() => Watcher(reloader) != broken);

            File.WriteAllText(_file, Json("x > 100"));
            await Until(() => !Run(reloader, 50));
        }

        [Fact]
        public async Task LockedFile_IsReportedOnce_AndLoadedWhenReleased()
        {
            File.WriteAllText(_file, Json("x > 10"));
            using var reloader = WatchAndCheck(_file);
            var failures = 0;
            reloader.ReloadFailed += (_, _) => Interlocked.Increment(ref failures);

            using (var file = new FileStream(_file, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(System.Text.Encoding.UTF8.GetBytes(Json("x > 100")));
                file.Flush();
                await Until(() => Volatile.Read(ref failures) > 0);
                await Task.Delay(1500, TestContext.Current.CancellationToken);
            }

            await Until(() => !Run(reloader, 50));
            Volatile.Read(ref failures).Should().Be(1);
        }

        [Fact]
        public async Task UnchangedFile_IsNotReloaded()
        {
            File.WriteAllText(_file, Json("x > 10"));
            using var reloader = WatchAndCheck(_file, checkMs: 20);
            var reloads = 0;
            reloader.Reloaded += (_, _) => Interlocked.Increment(ref reloads);

            await Task.Delay(500, TestContext.Current.CancellationToken);

            Volatile.Read(ref reloads).Should().Be(0);
        }

        private static FileSystemWatcher Watcher(WorkflowReloader reloader) => (FileSystemWatcher)typeof(WorkflowReloader)
            .GetField("_watcher", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(reloader)!;

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task FileChange_SwapsCurrent(bool saveViaTemporaryFile)
        {
            File.WriteAllText(_file, Json("x > 10"));
            using var reloader = Watch();
            var reloaded = new ConcurrentQueue<WorkflowReloadedEventArgs>();
            reloader.Reloaded += (_, e) => reloaded.Enqueue(e);
            var failures = new ConcurrentQueue<string>();
            reloader.ReloadFailed += (_, e) => failures.Enqueue(e.Error.ToString());
            var original = reloader.Current;
            Run(reloader, 5).Should().BeFalse();

            if (saveViaTemporaryFile)
            {
                File.WriteAllText(_file + ".tmp", Json("x > 1"));
                File.Move(_file + ".tmp", _file, overwrite: true);
            }
            else
            {
                File.WriteAllText(_file, Json("x > 1"));
            }

            await Until(() => !reloaded.IsEmpty, () => $"failed reloads: [{string.Join(", ", failures)}]");
            Run(reloader, 5).Should().BeTrue();
            reloaded.TryPeek(out var args).Should().BeTrue();
            args!.Previous.Should().BeSameAs(original);
        }

        [Fact]
        public async Task RapidSaves_CauseOneReload()
        {
            File.WriteAllText(_file, Json("x > 0"));
            using var reloader = Watch(debounceMs: 1000);
            var reloads = 0;
            reloader.Reloaded += (_, _) => Interlocked.Increment(ref reloads);

            for (var i = 1; i <= 10; i++)
            {
                File.WriteAllText(_file, Json($"x > {i}"));
            }

            await Until(() => Volatile.Read(ref reloads) > 0);
            await Task.Delay(1500, TestContext.Current.CancellationToken);
            reloads.Should().Be(1);
            Run(reloader, 10).Should().BeFalse("the last save must win");
            Run(reloader, 11).Should().BeTrue();
        }

        public static TheoryData<string> BrokenFiles => new()
        {
            "{ not json",
            Json("x >"),          // syntax error
            Json("x.Nope > 1"),   // only found by compiling
            Json()                // no active rules
        };

        [Theory]
        [MemberData(nameof(BrokenFiles))]
        public void BrokenFile_KeepsLastGoodWorkflow_AndRecovers(string broken)
        {
            File.WriteAllText(_file, Json("x > 1"));
            using var reloader = Manual();
            var failures = new List<WorkflowReloadFailedEventArgs>();
            reloader.ReloadFailed += (_, e) => failures.Add(e);
            var good = reloader.Current;

            File.WriteAllText(_file, broken);
            reloader.ReloadNow().Should().BeFalse();

            reloader.Current.Should().BeSameAs(good);
            Run(reloader, 5).Should().BeTrue();
            failures.Should().ContainSingle().Which.Error.Should().NotBeOfType<TargetInvocationException>();

            File.WriteAllText(_file, Json("x > 100"));
            reloader.ReloadNow().Should().BeTrue();
            Run(reloader, 5).Should().BeFalse();
        }

        [Theory]
        [MemberData(nameof(BrokenFiles))]
        public void BrokenFileAtStartup_Throws(string broken)
        {
            File.WriteAllText(_file, broken);

            var act = () => Manual();

            act.Should().Throw<Exception>().Which.Should().NotBeOfType<TargetInvocationException>();
        }

        [Fact]
        public void MissingFileAtStartup_Throws()
        {
            var act = () => Manual();
            act.Should().Throw<FileNotFoundException>();
        }

        [Fact]
        public void DeactivatingARule_Reloads()
        {
            var workflow = new Workflow
            {
                Rules = { new Rule { Description = "a", Expression = "x > 0" }, new Rule { Description = "b", Expression = "x > 100" } }
            };
            File.WriteAllText(_file, JsonRuleLoader.Serialize(workflow));
            using var reloader = Manual();
            Run(reloader, 5).Should().BeFalse();

            workflow.Rules[1].IsActive = false;
            File.WriteAllText(_file, JsonRuleLoader.Serialize(workflow));

            reloader.ReloadNow().Should().BeTrue();
            Run(reloader, 5).Should().BeTrue();
        }

        [Fact]
        public void ExecutionInProgress_FinishesOnOldWorkflow()
        {
            File.WriteAllText(_file, Json("x > 1", "x > 2"));
            using var reloader = Manual();

            using var running = reloader.Current.Execute(new RuleParameter("x", typeof(int), 5)).GetEnumerator();
            running.MoveNext().Should().BeTrue();

            File.WriteAllText(_file, Json("x > 100"));
            reloader.ReloadNow().Should().BeTrue();

            running.MoveNext().Should().BeTrue();
            running.Current.RuleDescription.Should().Be("x > 2");
            running.Current.Success.Should().BeTrue();
            running.MoveNext().Should().BeFalse();
            Run(reloader, 5).Should().BeFalse();
        }

        [Fact]
        public async Task ConcurrentExecution_DuringReloads_AlwaysSeesAWholeVersion()
        {
            // Both rules in a version have the same outcome for x = 0, so a mix would be visible.
            string Version(int i) => i % 2 == 0 ? Json("x == 0", "x < 1") : Json("x == 1", "x > 0");
            File.WriteAllText(_file, Version(0));
            using var reloader = Manual();
            using var stop = new CancellationTokenSource();

            // Dedicated threads: other tests may keep the thread pool busy.
            using var running = new CountdownEvent(4);
            var workers = Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(() =>
            {
                var runs = 0;
                while (!stop.IsCancellationRequested)
                {
                    var results = reloader.Current.ExecuteParallel(new RuleParameter("x", typeof(int), 0));
                    results.Should().HaveCount(2);
                    results[0].Success.Should().Be(results[1].Success);
                    if (runs++ == 0)
                        running.Signal();
                }
                return runs;
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            running.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken).Should().BeTrue();

            for (var i = 1; i <= 20; i++)
            {
                File.WriteAllText(_file, Version(i));
                reloader.ReloadNow().Should().BeTrue();
            }

            stop.Cancel();
            (await Task.WhenAll(workers)).Should().OnlyContain(runs => runs > 0);
        }

        [Fact]
        public void OldVersions_AreCollected()
        {
            File.WriteAllText(_file, Json("x > 0"));
            using var reloader = Manual();

            var contexts = ReloadMany(reloader, 100);

            for (var i = 0; i < 20 && contexts.Any(c => c.IsAlive); i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            contexts.Count(c => c.IsAlive).Should().Be(0, "replaced workflows must not keep their load contexts alive");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private List<WeakReference> ReloadMany(WorkflowReloader reloader, int count)
        {
            var contexts = new List<WeakReference>();
            for (var i = 1; i <= count; i++)
            {
                contexts.Add(ContextOf(reloader.Current));
                File.WriteAllText(_file, Json($"x > {i}"));
                reloader.ReloadNow().Should().BeTrue();
                reloader.Current.Execute(new RuleParameter("x", typeof(int), i)).ToList();
            }
            return contexts;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference ContextOf(Workflow workflow)
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var compiler = typeof(Workflow).GetField("_compiler", flags)!.GetValue(workflow)!;
            return new WeakReference(compiler.GetType().GetField("_context", flags)!.GetValue(compiler)!);
        }

        [Fact]
        public void FileInUse_IsRetried()
        {
            File.WriteAllText(_file, Json("x > 100"));
            var failuresLeft = 0;
            using var reloader = Manual(path => failuresLeft-- > 0
                ? throw new IOException("The file is being used by another process.")
                : JsonRuleLoader.LoadWorkflowFromFile(path));

            File.WriteAllText(_file, Json("x > 1"));
            failuresLeft = 3;

            reloader.ReloadNow().Should().BeTrue();
            Run(reloader, 5).Should().BeTrue();
        }

        [Fact]
        public void LoaderReturningTheLiveWorkflow_IsRejected()
        {
            File.WriteAllText(_file, "");
            var shared = new Workflow { Rules = { new Rule { Expression = "x > 0" } } };
            using var reloader = Manual(_ => shared);
            Exception? error = null;
            reloader.ReloadFailed += (_, e) => error = e.Error;

            reloader.ReloadNow().Should().BeFalse();

            error.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain("new workflow");
            Run(reloader, 5).Should().BeTrue();
        }

        [Fact]
        public async Task ThrowingEventHandler_DoesNotStopReloading()
        {
            File.WriteAllText(_file, Json("x > 100"));
            using var reloader = Watch();
            reloader.Reloaded += (_, _) => throw new InvalidOperationException("handler");

            File.WriteAllText(_file, Json("x > 50"));
            await Until(() => Run(reloader, 75));
            File.WriteAllText(_file, Json("x > 1"));
            await Until(() => Run(reloader, 5));
        }

        [Fact]
        public async Task Dispose_StopsWatching_AndCurrentStaysUsable()
        {
            File.WriteAllText(_file, Json("x > 1"));
            var reloader = Watch();
            reloader.Dispose();

            File.WriteAllText(_file, Json("x > 100"));
            await Task.Delay(500, TestContext.Current.CancellationToken);

            Run(reloader, 5).Should().BeTrue();
            reloader.Invoking(r => r.ReloadNow()).Should().Throw<ObjectDisposedException>();
        }
    }
}
