#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace PowerSimBuilder.Physics;

public sealed record PhysicsInsertionResult(
    InsertOutcome Outcome,
    string? NewCode,
    string? ErrorMessage)
{
    public bool Succeeded => ErrorMessage == null && Outcome == InsertOutcome.Inserted;
}

public static class PhysicsInsertionFlow
{
    public static bool IsPhysicsTarget(string? componentType)
        => !string.Equals(componentType, "ControllerBox", StringComparison.Ordinal);

    public static PhysicsInsertionResult TryInsert(
        string? currentCode,
        PhysicsModelEntry? entry,
        PhysicsPortMapping? customMapping = null)
    {
        if (currentCode == null) return Fail("Current Python code is null.");
        if (entry == null) return Fail("No physics model was selected.");

        if (!File.Exists(entry.FmuPath))
            return Fail("FMU file not found: " + entry.FmuPath);

        if (!string.Equals(entry.Info.FmiType, "CoSimulation", StringComparison.Ordinal))
            return Fail("Only CoSimulation FMUs are supported (got "
                + entry.Info.FmiType + ").");

        try
        {
            var modelYamlPath = Path.Combine(entry.ModelDirectory, "model.yaml");
            var mapping = customMapping ?? ModelYaml.ReadPortMapping(modelYamlPath);

            var info = entry.Info;
            var helper = PhysicsSnippetBuilder.BuildHelper();
            var initBlock = PhysicsSnippetBuilder.BuildInsertionBlock(
                info, entry.FmuRelativePath, mapping: mapping);

            // Phase 1b: merge existing + new bus variables and regenerate
            var existingBus = PhysicsSnippetBuilder.ExtractBusVariables(currentCode);
            var newBus = mapping.AllBusVariables;
            var mergedBus = new SortedSet<string>(existingBus, StringComparer.Ordinal);
            foreach (var v in newBus) mergedBus.Add(v);

            string codeForInsert = currentCode;
            if (mergedBus.Count > 0)
            {
                // Remove old bus block (if any), then prepend new block to init
                codeForInsert = PhysicsSnippetBuilder.RemoveBusBlock(currentCode);
                var busBlock = PhysicsSnippetBuilder.BuildBusDeclarationBlock(
                    new List<string>(mergedBus));
                initBlock = busBlock + initBlock;
            }

            var updateBlock = PhysicsSnippetBuilder.BuildUpdateBlock(
                info, mapping: mapping);

            var (outcome, code) = PhysicsSnippetInserter.Insert(
                codeForInsert, info.ModelName, initBlock, helper, updateBlock);

            return new PhysicsInsertionResult(outcome, code, null);
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    private static PhysicsInsertionResult Fail(string message)
        => new PhysicsInsertionResult(InsertOutcome.NoInitFound, null, message);
}