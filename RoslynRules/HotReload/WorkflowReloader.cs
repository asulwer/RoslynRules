using Microsoft.Extensions.Logging;
using RoslynRules.Compiler;
using RoslynRules.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace RoslynRules.HotReload
{
    /// <summary>
    /// Serves a compiled workflow from a rules file and replaces it when the file changes,
    /// without restarting the process.
    /// <para>
    /// A reload builds a new workflow and swaps it in atomically; the old one is left as it was, so
    /// executions already in progress finish against the version they started with. If the changed
    /// file cannot be loaded, validated or compiled, the last good workflow keeps being served.
    /// </para>
    /// <para>
    /// Rules files are compiled as trusted, full-trust code. Anyone who can write to the watched
    /// file can run code in this process.
    /// </para>
    /// </summary>
    public sealed class WorkflowReloader : IDisposable
    {
        private const int MaxReadAttempts = 10;
        private static readonly TimeSpan ReadRetryDelay = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(250);

        // Notifications can be missed on network drives, in containers and when the folder is replaced, so the
        // file itself is checked as well.
        private static readonly TimeSpan DefaultCheckInterval = TimeSpan.FromSeconds(5);

        private readonly string _path;
        private readonly RuleParameter[] _parameters;
        private readonly Func<string, Workflow> _loader;
        private readonly string[]? _additionalNamespaces;
        private readonly AssemblyReferenceProvider? _referenceProvider;
        private readonly TimeSpan _debounce;
        private readonly TimeSpan _checkInterval;
        private readonly ILogger? _logger;

        private readonly object _reloadLock = new();
        private readonly object _signal = new();
        private bool _changePending; // guarded by _signal
        private bool _watcherFailed; // guarded by _signal
        private FileSystemWatcher? _watcher; // guarded by _signal
        private FileState _loadedState; // guarded by _reloadLock
        private bool _isUnreadable; // guarded by _reloadLock; the file is there, but could not be read
        private volatile Workflow _current;
        private volatile bool _disposed;

        /// <summary>
        /// The workflow currently being served. Always compiled and valid. Read it once per unit of
        /// work if several calls must see the same version. Remains usable after disposal.
        /// </summary>
        public Workflow Current => _current;

        /// <summary>
        /// Fired after a changed file was swapped in. File changes raise it on a background thread.
        /// </summary>
        public event EventHandler<WorkflowReloadedEventArgs>? Reloaded;

        /// <summary>
        /// Fired when a reload failed and <see cref="Current"/> was left unchanged. File changes
        /// raise it on a background thread.
        /// </summary>
        public event EventHandler<WorkflowReloadFailedEventArgs>? ReloadFailed;

        private WorkflowReloader(string path, RuleParameter[] parameters, Func<string, Workflow> loader,
            string[]? additionalNamespaces, AssemblyReferenceProvider? referenceProvider, TimeSpan debounce, TimeSpan checkInterval, ILogger? logger)
        {
            _path = path;
            _parameters = parameters;
            _loader = loader;
            _additionalNamespaces = additionalNamespaces;
            _referenceProvider = referenceProvider;
            _debounce = debounce;
            _logger = logger;
            _checkInterval = checkInterval;

            try
            {
                lock (_reloadLock)
                {
                    // Watch before the first load so a change made while it compiles is not missed.
                    StartWatcher();
                    _loadedState = FileState.Of(path);
                    _current = Load();
                }
            }
            catch
            {
                Dispose();
                throw;
            }

            // A dedicated thread, because a thread-pool timer would be delayed for as long as the pool
            // is busy, and compiling would block a pool thread for seconds.
            new Thread(ReloadOnChange) { IsBackground = true, Name = "RoslynRules hot reload" }.Start();
        }

        /// <summary>
        /// Loads and compiles a rules file, then watches it for changes.
        /// JIT-only: throws <see cref="Exceptions.AotCompatibilityException"/> under Native AOT.
        /// </summary>
        /// <param name="path">The rules file to load and watch.</param>
        /// <param name="parameter">Parameter name and type the rules are compiled for. Stays the same across reloads.</param>
        /// <param name="loader">
        /// Creates a new, uncompiled workflow from the file path, for example
        /// <c>path => JsonRuleLoader.LoadWorkflowFromFile(path)</c>. Attach loggers and event handlers
        /// here: every reload starts from a new workflow, so they are not carried over.
        /// </param>
        /// <param name="additionalNamespaces">Extra namespaces for expression compilation.</param>
        /// <param name="referenceProvider">Optional custom assembly reference provider.</param>
        /// <param name="debounce">How long the file must be unchanged before it is reloaded. Defaults to 250 ms.</param>
        /// <param name="logger">Optional logger for reloads, failures and exceptions thrown by event handlers.</param>
        /// <exception cref="FileNotFoundException">Thrown when the file does not exist.</exception>
        /// <remarks>
        /// The first load has no earlier version to fall back on, so any load, validation or
        /// compilation error is thrown to the caller.
        /// </remarks>
        public static WorkflowReloader Watch(
            string path,
            RuleParameter parameter,
            Func<string, Workflow> loader,
            string[]? additionalNamespaces = null,
            AssemblyReferenceProvider? referenceProvider = null,
            TimeSpan? debounce = null,
            ILogger? logger = null)
            => Watch(path, parameter, loader, additionalNamespaces, referenceProvider, debounce, logger, DefaultCheckInterval);

        /// <summary>
        /// Loads and compiles a rules file whose rules use several parameters, then watches it for changes.
        /// Otherwise the same as
        /// <see cref="Watch(string, RuleParameter, Func{string, Workflow}, string[], AssemblyReferenceProvider, TimeSpan?, ILogger)"/>.
        /// </summary>
        /// <param name="path">The rules file to load and watch.</param>
        /// <param name="parameters">Names and types the rules are compiled for. They stay the same across reloads.</param>
        /// <param name="loader">Creates a new, uncompiled workflow from the file path.</param>
        /// <param name="additionalNamespaces">Extra namespaces for expression compilation.</param>
        /// <param name="referenceProvider">Optional custom assembly reference provider.</param>
        /// <param name="debounce">How long the file must be unchanged before it is reloaded. Defaults to 250 ms.</param>
        /// <param name="logger">Optional logger for reloads, failures and exceptions thrown by event handlers.</param>
        /// <exception cref="FileNotFoundException">Thrown when the file does not exist.</exception>
        /// <exception cref="ArgumentException">Thrown when the list is empty or has the same name twice.</exception>
        public static WorkflowReloader Watch(
            string path,
            IEnumerable<RuleParameter> parameters,
            Func<string, Workflow> loader,
            string[]? additionalNamespaces = null,
            AssemblyReferenceProvider? referenceProvider = null,
            TimeSpan? debounce = null,
            ILogger? logger = null)
            => Watch(path, Execution.RuleInput.From(parameters), loader, additionalNamespaces, referenceProvider, debounce, logger, DefaultCheckInterval);

        internal static WorkflowReloader Watch(
            string path,
            Execution.RuleInput input,
            Func<string, Workflow> loader,
            string[]? additionalNamespaces,
            AssemblyReferenceProvider? referenceProvider,
            TimeSpan? debounce,
            ILogger? logger,
            TimeSpan checkInterval)
        {
            AotCompatibility.ThrowIfAot(nameof(WorkflowReloader) + "." + nameof(Watch));
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            ArgumentNullException.ThrowIfNull(input.First, "parameter");
            ArgumentNullException.ThrowIfNull(loader);
            if (debounce < TimeSpan.Zero || debounce > TimeSpan.FromDays(1))
                throw new ArgumentOutOfRangeException(nameof(debounce), debounce, "Debounce must be between zero and one day.");

            var fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException($"Rules file '{fullPath}' does not exist.", fullPath);

            return new WorkflowReloader(fullPath, input.ToSchema(), loader, additionalNamespaces, referenceProvider,
                debounce ?? DefaultDebounce, checkInterval, logger);
        }

        /// <summary>
        /// Reloads the file immediately on the calling thread, whether or not it changed. Useful where
        /// file change notifications are unreliable, such as network shares and containers.
        /// </summary>
        /// <returns>True if the new workflow is now current; false if the reload failed and
        /// <see cref="ReloadFailed"/> was raised.</returns>
        public bool ReloadNow()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return TryReload(isBackground: false);
        }

        /// <summary>
        /// Stops watching the file. <see cref="Current"/> remains usable. A reload already in
        /// progress is discarded.
        /// </summary>
        public void Dispose()
        {
            _disposed = true;
            lock (_signal)
            {
                _watcher?.Dispose();
                Monitor.Pulse(_signal); // let the reload thread end
            }
        }

        private void ScheduleReload()
        {
            lock (_signal)
            {
                _changePending = true;
                Monitor.Pulse(_signal);
            }
        }

        private void ReloadOnChange()
        {
            while (true)
            {
                bool wasNotified;
                lock (_signal)
                {
                    if (!_changePending && !_disposed)
                        Monitor.Wait(_signal, _checkInterval);

                    wasNotified = _changePending;
                    WaitUntilQuiet();
                }

                if (_disposed)
                    return;

                if (!wasNotified)
                {
                    if (FileState.Of(_path) == LoadedState(out var isUnreadable))
                    {
                        RestartWatcherAfterFailure();
                        if (isUnreadable)
                            TryReload(isBackground: true); // another program may have released it by now
                        continue;
                    }

                    // The watcher did not notice, so it may be watching a folder that no longer exists. Whoever
                    // is writing the file gets the same time to finish as with a notification.
                    lock (_signal)
                    {
                        _watcherFailed = true;
                        _changePending = true;
                        WaitUntilQuiet();
                    }
                    if (_disposed)
                        return;
                }

                RestartWatcherAfterFailure();
                TryReload(isBackground: true);
            }
        }

        /// <summary>Starts waiting again on every further change, so a burst of saves causes one reload.</summary>
        private void WaitUntilQuiet()
        {
            while (_changePending && !_disposed)
            {
                _changePending = false;
                Monitor.Wait(_signal, _debounce);
            }
        }

        private static bool IsUnreadable(Exception ex) => ex is IOException or UnauthorizedAccessException;

        private FileState LoadedState(out bool isUnreadable)
        {
            lock (_reloadLock)
            {
                isUnreadable = _isUnreadable;
                return _loadedState;
            }
        }

        private void RestartWatcherAfterFailure()
        {
            lock (_signal)
            {
                if (!_watcherFailed || _disposed)
                    return;
            }

            try
            {
                StartWatcher();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Usually because the folder is missing. The next check tries again.
                _logger?.LogDebug(ex, "The folder of rules file {Path} cannot be watched at the moment", _path);
            }
        }

        private void StartWatcher()
        {
            var watcher = new FileSystemWatcher(Path.GetDirectoryName(_path)!, Path.GetFileName(_path))
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime
            };
            try
            {
                watcher.Changed += (_, _) => ScheduleReload();
                watcher.Created += (_, _) => ScheduleReload();
                watcher.Renamed += (_, _) => ScheduleReload(); // editors that save via a temporary file
                watcher.Error += OnWatcherError;
                watcher.EnableRaisingEvents = true;
            }
            catch
            {
                watcher.Dispose();
                throw;
            }

            lock (_signal)
            {
                _watcher?.Dispose();
                _watcher = watcher;
                _watcherFailed = false;
                if (_disposed)
                    watcher.Dispose();
            }
        }

        private void OnWatcherError(object sender, ErrorEventArgs e)
        {
            // Notifications may have been lost, and some errors stop the watcher for good.
            _logger?.LogWarning(e.GetException(), "Watching rules file {Path} reported an error; reloading it", _path);
            lock (_signal)
                _watcherFailed = true;
            ScheduleReload();
        }

        /// <param name="isBackground">Report only once that the file cannot be read, not on every attempt.</param>
        private bool TryReload(bool isBackground)
        {
            Workflow next, previous;
            var wasUnreadable = false;
            try
            {
                lock (_reloadLock)
                {
                    if (_disposed)
                        return false;

                    wasUnreadable = _isUnreadable;

                    // Before reading, so that a change made in the meantime is noticed.
                    _loadedState = FileState.Of(_path);
                    try
                    {
                        next = Load();
                        _isUnreadable = false;
                    }
                    catch (Exception ex)
                    {
                        _isUnreadable = _loadedState.Exists && IsUnreadable(ex);
                        throw;
                    }

                    if (_disposed)
                        return false;

                    // Dropping the reference is enough to free the old version: its assemblies are
                    // collected once the last execution using it has finished.
                    previous = _current;
                    _current = next;
                }
            }
            catch (Exception ex)
            {
                if (_disposed)
                    return false;

                if (isBackground && wasUnreadable && IsUnreadable(ex))
                    return false;

                _logger?.LogError(ex, "Reloading rules file {Path} failed; still serving the last good workflow", _path);
                Raise(ReloadFailed, new WorkflowReloadFailedEventArgs(ex));
                return false;
            }

            _logger?.LogInformation("Reloaded rules file {Path} (workflow version {Version})", _path, next.Version);
            Raise(Reloaded, new WorkflowReloadedEventArgs(next, previous));
            return true;
        }

        private Workflow Load()
        {
            var workflow = LoadWithRetry()
                ?? throw new InvalidOperationException($"The loader returned null for rules file '{_path}'.");

            // Changes to the live instance would be used before they are validated here.
            if (ReferenceEquals(workflow, _current))
                throw new InvalidOperationException("The loader must return a new workflow each time it is called.");

            workflow.Validate();

            // Validation only checks syntax; errors such as an unknown property surface here.
            workflow.Compile(_parameters, _additionalNamespaces, _referenceProvider);
            return workflow;
        }

        /// <summary>
        /// Calls the loader, retrying while another process is still writing or replacing the file.
        /// </summary>
        private Workflow? LoadWithRetry()
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return _loader(_path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                    && attempt < MaxReadAttempts && !_disposed)
                {
                    Thread.Sleep(ReadRetryDelay);
                }
            }
        }

        private void Raise<TArgs>(EventHandler<TArgs>? handler, TArgs args) where TArgs : EventArgs
        {
            try
            {
                handler?.Invoke(this, args);
            }
            catch (Exception ex)
            {
                // Usually on a background thread, where an unhandled exception would end the process.
                _logger?.LogError(ex, "An event handler of the reloader for {Path} threw an exception", _path);
            }
        }

        /// <summary>What can be seen of a file without reading it.</summary>
        private readonly record struct FileState(bool Exists, DateTime LastWriteUtc, long Length)
        {
            public static FileState Of(string path)
            {
                try
                {
                    // Kubernetes replaces what a link points to and leaves the link as it is.
                    var file = new FileInfo(path);
                    if (file.LinkTarget is not null && file.ResolveLinkTarget(returnFinalTarget: true) is FileInfo target)
                        file = target;
                    return file.Exists ? new FileState(true, file.LastWriteTimeUtc, file.Length) : default;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return default;
                }
            }
        }
    }
}
