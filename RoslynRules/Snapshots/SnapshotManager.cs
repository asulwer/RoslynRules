using System;
using System.IO;

namespace RoslynRules.Snapshots;

/// <summary>
/// Central manager for creating, saving, and loading snapshots.
/// 
/// A snapshot stores rule definitions, not compiled code, so a restored workflow must be
/// compiled, or bound with <see cref="Models.Workflow.BindCompiled"/> under AOT, before it can run.
/// </summary>
public static class SnapshotManager
{
    // ============ JIT ONLY: Create snapshots ============

    /// <summary>
    /// Creates a snapshot from a compiled workflow.
    /// JIT ONLY: requires reflection access to compiled rule state.
    /// </summary>
    public static WorkflowSnapshot CreateSnapshot(CompiledWorkflow compiledWorkflow)
    {
        return compiledWorkflow.ToSnapshot();
    }

    /// <summary>
    /// Compiles a workflow and immediately creates a snapshot.
    /// JIT ONLY: requires Roslyn compilation.
    /// </summary>
    public static WorkflowSnapshot CompileAndSnapshot(
        Models.Workflow workflow,
        Models.RuleParameter parameter,
        string[]? additionalNamespaces = null,
        Compiler.AssemblyReferenceProvider? referenceProvider = null)
    {
        var compiled = CompiledWorkflow.Compile(workflow, parameter, additionalNamespaces, referenceProvider);
        return CreateSnapshot(compiled);
    }

    /// <summary>
    /// Saves a snapshot using the provided serializer.
    /// AOT SAFE: no compilation required.
    /// </summary>
    public static void SaveSnapshot(WorkflowSnapshot snapshot, ISnapshotSerializer serializer, string filePath)
    {
        serializer.SaveWorkflowToFile(snapshot, filePath);
    }

    // ============ AOT Safe: Load and restore snapshots ============

    /// <summary>
    /// Loads a workflow snapshot from a file using the provided serializer.
    /// AOT SAFE: no reflection required for deserialization.
    /// </summary>
    public static WorkflowSnapshot LoadSnapshot(ISnapshotSerializer serializer, string filePath)
    {
        return serializer.LoadWorkflowFromFile(filePath);
    }

    /// <summary>
    /// Loads a workflow snapshot from a string using the provided serializer.
    /// AOT SAFE: no reflection required for deserialization.
    /// </summary>
    public static WorkflowSnapshot LoadSnapshotFromString(ISnapshotSerializer serializer, string data)
    {
        return serializer.DeserializeWorkflow(data);
    }

    /// <summary>
    /// Restores an uncompiled workflow from a snapshot. Before executing it, call
    /// <see cref="Models.Workflow.Compile"/>, or <see cref="Models.Workflow.BindCompiled"/> under AOT.
    /// AOT SAFE: rule Ids are preserved, so build-time compiled rules can be bound to it.
    /// </summary>
    public static Models.Workflow RestoreWorkflow(WorkflowSnapshot snapshot)
    {
        return snapshot.ToWorkflow();
    }

    /// <summary>
    /// Restores and compiles a workflow from a snapshot.
    /// JIT ONLY: requires Roslyn compilation.
    /// </summary>
    public static CompiledWorkflow RestoreAndCompile(
        WorkflowSnapshot snapshot,
        Models.RuleParameter parameter,
        string[]? additionalNamespaces = null,
        Compiler.AssemblyReferenceProvider? referenceProvider = null)
    {
        var workflow = snapshot.ToWorkflow();
        return CompiledWorkflow.Compile(workflow, parameter, additionalNamespaces, referenceProvider);
    }
}
