using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

namespace RoslynRules.Models
{
    /// <summary>
    /// Wraps a typed compiled delegate and provides fast invocation from RuleParameter values.
    /// Eliminates the need for slow DynamicInvoke by extracting parameter values and calling directly.
    /// Supports exactly one input parameter.
    /// </summary>
    internal abstract class CompiledDelegate
    {
        /// <summary>
        /// Invokes the compiled delegate with the value extracted from the RuleParameter.
        /// </summary>
        /// <param name="parameter">Runtime parameter value.</param>
        /// <returns>Delegate return value.</returns>
        public abstract object? Invoke(object? parameter);
    }

    /// <summary>
    /// A compiled delegate that can be awaited. Asynchronous execution must check for this type, not
    /// for a specific wrapper, whose type arguments depend on the rule.
    /// </summary>
    internal abstract class CompiledAsyncDelegate : CompiledDelegate
    {
        /// <summary>
        /// Invokes the compiled delegate without blocking while it runs.
        /// </summary>
        public abstract Task<object?> InvokeAsync(object? parameter);
    }

    /// <summary>
    /// Typed compiled delegate for functions with 1 parameter returning a value.
    /// </summary>
    /// <typeparam name="TParam">Parameter type.</typeparam>
    /// <typeparam name="TReturn">Return type.</typeparam>
    internal sealed class CompiledFunc<TParam, TReturn> : CompiledDelegate
    {
        private readonly Func<TParam, TReturn> _delegate;

        public CompiledFunc(Func<TParam, TReturn> del) => _delegate = del;

        public override object? Invoke(object? parameter)
        {
            if (parameter is null)
                throw new ArgumentNullException(nameof(parameter), "Rule parameter cannot be null for this delegate.");

            var arg = (TParam)parameter;
            return _delegate(arg);
        }
    }

    /// <summary>
    /// Typed compiled delegate for actions with 1 parameter (void return).
    /// </summary>
    /// <typeparam name="TParam">Parameter type.</typeparam>
    internal sealed class CompiledAction<TParam> : CompiledDelegate
    {
        private readonly Action<TParam> _delegate;

        public CompiledAction(Action<TParam> del) => _delegate = del;

        public override object? Invoke(object? parameter)
        {
            if (parameter is null)
                throw new ArgumentNullException(nameof(parameter), "Rule parameter cannot be null for this delegate.");

            var arg = (TParam)parameter;
            _delegate(arg);
            return null;
        }
    }

    /// <summary>
    /// Typed compiled delegate for async functions with 1 parameter returning Task&lt;TReturn>.
    /// The Invoke method unwraps the task and returns the result synchronously.
    /// </summary>
    /// <typeparam name="TParam">Parameter type.</typeparam>
    /// <typeparam name="TReturn">Return type (inside Task).</typeparam>
    internal sealed class CompiledAsyncFunc<TParam, TReturn> : CompiledAsyncDelegate
    {
        private readonly Func<TParam, Task<TReturn>> _delegate;

        public CompiledAsyncFunc(Func<TParam, Task<TReturn>> del) => _delegate = del;

        public override object? Invoke(object? parameter)
        {
            if (parameter is null)
                throw new ArgumentNullException(nameof(parameter), "Rule parameter cannot be null for this delegate.");

            var arg = (TParam)parameter;
            // For sync execution, block and unwrap the task.
            // Use ExecuteAsync for true async execution.
            return WithoutContext.Run(_delegate, arg).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Asynchronous invocation that properly awaits the task.
        /// </summary>
        public override async Task<object?> InvokeAsync(object? parameter)
        {
            if (parameter is null)
                throw new ArgumentNullException(nameof(parameter), "Rule parameter cannot be null for this delegate.");

            var arg = (TParam)parameter;
            return await WithoutContext.Run(_delegate, arg).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Typed compiled delegate for async actions with 1 parameter returning Task.
    /// </summary>
    /// <typeparam name="TParam">Parameter type.</typeparam>
    internal sealed class CompiledAsyncAction<TParam> : CompiledAsyncDelegate
    {
        private readonly Func<TParam, Task> _delegate;

        public CompiledAsyncAction(Func<TParam, Task> del) => _delegate = del;

        public override object? Invoke(object? parameter)
        {
            if (parameter is null)
                throw new ArgumentNullException(nameof(parameter), "Rule parameter cannot be null for this delegate.");

            var arg = (TParam)parameter;
            // Block for sync execution path.
            WithoutContext.Run(_delegate, arg).GetAwaiter().GetResult();
            return null;
        }

        /// <summary>
        /// Asynchronous invocation that properly awaits the task.
        /// </summary>
        public override async Task<object?> InvokeAsync(object? parameter)
        {
            if (parameter is null)
                throw new ArgumentNullException(nameof(parameter), "Rule parameter cannot be null for this delegate.");

            var arg = (TParam)parameter;
            await WithoutContext.Run(_delegate, arg).ConfigureAwait(false);
            return null;
        }
    }

    /// <summary>
    /// AOT-safe compiled delegate backed by a pre-built invoker function. The invoker receives the
    /// execution engine's parameter value (a rule takes exactly one parameter) and returns the
    /// result. Unlike <see cref="CompiledFunc{TParam,TReturn}"/>, both construction and invocation
    /// require no reflection, so this is safe under Native AOT. The RoslynRules source generator
    /// emits the invoker with an explicit cast.
    /// </summary>
    internal sealed class CompiledInvoker : CompiledDelegate
    {
        private readonly Func<object?, object?> _invoker;

        public CompiledInvoker(Func<object?, object?> invoker)
            => _invoker = invoker ?? throw new ArgumentNullException(nameof(invoker));

        public override object? Invoke(object? parameter) => _invoker(parameter);
    }

    /// <summary>
    /// AOT-safe compiled delegate for asynchronous expressions/actions, backed by a pre-built
    /// invoker that returns <see cref="Task{Object}"/>. The synchronous <see cref="Invoke"/>
    /// blocks and unwraps (mirroring the other async wrappers); the async execution path calls
    /// <see cref="InvokeAsync"/> directly. No reflection or DynamicInvoke — safe under Native AOT.
    /// </summary>
    internal sealed class CompiledAsyncInvoker : CompiledAsyncDelegate
    {
        private readonly Func<object?, Task<object?>> _invoker;

        public CompiledAsyncInvoker(Func<object?, Task<object?>> invoker)
            => _invoker = invoker ?? throw new ArgumentNullException(nameof(invoker));

        public override object? Invoke(object? parameter)
            => WithoutContext.Run(_invoker, parameter).GetAwaiter().GetResult();

        public override Task<object?> InvokeAsync(object? parameter) => WithoutContext.Run(_invoker, parameter);
    }

    /// <summary>
    /// Starts the async code of a rule without the caller's synchronization context. An await in the rule would
    /// otherwise continue on, for example, the UI thread of a desktop app. If that thread is waiting for the
    /// rule, both would wait forever.
    /// </summary>
    internal static class WithoutContext
    {
        public static TTask Run<TArg, TTask>(Func<TArg, TTask> start, TArg argument) where TTask : Task
        {
            var context = SynchronizationContext.Current;
            if (context is null)
                return start(argument);

            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                return start(argument);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(context);
            }
        }
    }

    /// <summary>
    /// Factory that creates the appropriate CompiledDelegate wrapper from a raw Delegate.
    /// Supports single and multiple input parameters.
    /// Automatically detects async delegates (returning Task or Task&lt;T>) and wraps accordingly.
    /// </summary>
    internal static class CompiledDelegateFactory
    {
        /// <summary>
        /// Wraps a raw Delegate in a typed CompiledDelegate for fast invocation.
        /// Supports single and multi-parameter delegates.
        /// For multi-parameter delegates, uses DynamicInvoke (slower but necessary).
        /// Detects async signatures (Task/Task&lt;T> return types) automatically.
        /// </summary>
        /// <param name="del">The raw compiled delegate.</param>
        /// <returns>A CompiledDelegate wrapper.</returns>
        [RequiresUnreferencedCode("RoslynRules uses reflection to inspect delegate signatures and instantiate generic wrappers. This code may not work correctly with trimming or AOT.")]
        public static CompiledDelegate Wrap(Delegate del)
        {
            var type = del.GetType();
            var invoke = type.GetMethod("Invoke")!;
            var parameters = invoke.GetParameters();
            var returnType = invoke.ReturnType;

            // A rule takes exactly one parameter; wrap multiple values in a struct/class.
            if (parameters.Length != 1)
                throw new NotSupportedException(
                    $"Rules take exactly one parameter, but the compiled delegate has {parameters.Length}. " +
                    "Wrap multiple values in a struct or class and pass that single object.");

            var paramType = parameters[0].ParameterType;

            // Check for async signatures (Task or Task<T>)
            if (returnType == typeof(Task))
            {
                var wrapperType = typeof(CompiledAsyncAction<>).MakeGenericType(paramType);
                return (CompiledDelegate)Activator.CreateInstance(wrapperType, del)!;
            }

            if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var taskResultType = returnType.GetGenericArguments()[0];
                var wrapperType = typeof(CompiledAsyncFunc<,>).MakeGenericType(paramType, taskResultType);
                return (CompiledDelegate)Activator.CreateInstance(wrapperType, del)!;
            }

            // Synchronous delegates
            if (returnType == typeof(void))
            {
                var wrapperType = typeof(CompiledAction<>).MakeGenericType(paramType);
                return (CompiledDelegate)Activator.CreateInstance(wrapperType, del)!;
            }
            else
            {
                var wrapperType = typeof(CompiledFunc<,>).MakeGenericType(paramType, returnType);
                return (CompiledDelegate)Activator.CreateInstance(wrapperType, del)!;
            }
        }
    }
}
