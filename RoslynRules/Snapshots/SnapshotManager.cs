using System;
using System.Collections.Generic;
using System.IO;

namespace RoslynRules.Snapshots;

/// <summary>
/// Central manager for creating, saving, and loading snapshots.
/// 
/// A snapshot stores rule definitions, not compiled code. A restored workflow is compiled when it runs;
/// under AOT, bind it with <see cref="Models.Workflow.BindCompiled"/> first.
/// </summary>
public static class SnapshotManager
{
    // ============ Create snapshots ============

    /// <summary>
    /// Creates a snapshot of a workflow, compiled or not.
    /// AOT SAFE: only the rule definitions are copied.
    /// </summary>
    public static WorkflowSnapshot CreateSnapshot(Models.Workflow workflow)
    {
        return WorkflowSnapshot.FromWorkflow(workflow);
    }

    /// <summary>
    /// Compiles a workflow and creates a snapshot of it, so that only rules that compile are saved.
    /// JIT ONLY: requires Roslyn compilation.
    /// </summary>
    public static WorkflowSnapshot CompileAndSnapshot(
        Models.Workflow workflow,
        Models.RuleParameter parameter,
        string[]? additionalNamespaces = null,
        Compiler.AssemblyReferenceProvider? referenceProvider = null)
    {
        workflow.Compile(parameter, additionalNamespaces, referenceProvider);
        return CreateSnapshot(workflow);
    }

    /// <summary>
    /// Compiles a workflow whose rules use several parameters and creates a snapshot of it.
    /// JIT ONLY: requires Roslyn compilation.
    /// </summary>
    public static WorkflowSnapshot CompileAndSnapshot(
        Models.Workflow workflow,
        IEnumerable<Models.RuleParameter> parameters,
        string[]? additionalNamespaces = null,
        Compiler.AssemblyReferenceProvider? referenceProvider = null)
    {
        workflow.Compile(parameters, additionalNamespaces, referenceProvider);
        return CreateSnapshot(workflow);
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
    /// Restores a workflow from a snapshot. It is compiled on its first run, or by calling
    /// one of the <c>Compile</c> methods. Under AOT, call <see cref="Models.Workflow.BindCompiled"/> first.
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
    public static Models.Workflow RestoreAndCompile(
        WorkflowSnapshot snapshot,
        Models.RuleParameter parameter,
        string[]? additionalNamespaces = null,
        Compiler.AssemblyReferenceProvider? referenceProvider = null)
    {
        var workflow = snapshot.ToWorkflow();
        workflow.Compile(parameter, additionalNamespaces, referenceProvider);
        return workflow;
    }

    /// <summary>
    /// Restores and compiles a workflow whose rules use several parameters.
    /// JIT ONLY: requires Roslyn compilation.
    /// </summary>
    public static Models.Workflow RestoreAndCompile(
        WorkflowSnapshot snapshot,
        IEnumerable<Models.RuleParameter> parameters,
        string[]? additionalNamespaces = null,
        Compiler.AssemblyReferenceProvider? referenceProvider = null)
    {
        var workflow = snapshot.ToWorkflow();
        workflow.Compile(parameters, additionalNamespaces, referenceProvider);
        return workflow;
    }
}
