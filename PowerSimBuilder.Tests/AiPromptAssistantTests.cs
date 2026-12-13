// PowerSimBuilder.Tests/AiPromptAssistantTests.cs
using PowerSimBuilder.ComponentEdit;
using Xunit;

namespace PowerSimBuilder.Tests
{
    public class AiPromptAssistantTests
    {
        [Fact]
        public void PythonEditorForm_ShowsAiPromptButton_AndCapturesLastStderr()
        {
            using var plainForm = new PythonEditorForm(null, true, "def foo():\n    return 1\n");
            plainForm.Test_UpdateRegisterSnippetAvailability();
            Assert.True(plainForm.Test_BtnAiPromptVisible);
            Assert.True(plainForm.Test_MenuItemAiPromptVisible);

            plainForm.Test_SimulateExecutorCompleted(false, 1, "ZeroDivisionError: float division by zero");
            Assert.Equal(1, plainForm.Test_LastExitCode);
            Assert.Contains("ZeroDivisionError", plainForm.Test_LastStderr);
        }

        [Fact]
        public void AiPromptAssistantForm_OfflinePromptBuilder_SlimsLongFiles_AndTracksTier()
        {
            var shortRes = AiPromptAssistantForm.BuildPromptOffline(
                "def update(self, t, dt, sim_data):\n    return 0\n",
                mode: "auto",
                goal: "Clamp output",
                caretLine: 2,
                simTime: 60.0);
            Assert.Equal("component_logic", shortRes.ModeUsed);
            Assert.Equal("compact", shortRes.FreePlanTier);
            Assert.False(shortRes.SlimmingApplied);
            Assert.Contains("Clamp output", shortRes.PromptText);

            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 200; i++)
                sb.AppendLine($"# padding line {i}");
            sb.AppendLine("def target_block():");
            sb.AppendLine("    return 99");

            var longRes = AiPromptAssistantForm.BuildPromptOffline(
                sb.ToString(),
                mode: "debug_error",
                caretLine: 201,
                lastStderr: "ValueError: bad gain",
                slim: true);
            Assert.True(longRes.SlimmingApplied);
            Assert.Contains("omitted for Free Plan", longRes.PromptText);
            Assert.Contains("ValueError: bad gain", longRes.PromptText);
            Assert.Contains("def target_block()", longRes.PromptText);
        }

        [Fact]
        public void AiPromptAssistantForm_OfflineReplyExtractor_HandlesFencesAndRoleBlocks()
        {
            const string roleReply = @"Here is the implementation:
```python
# STABLE_USER_CODE_START:MwOven.F_StartOvenPid
self.globals[""heater_top_duty""] = 75.0
return 0
# STABLE_USER_CODE_END:MwOven.F_StartOvenPid
```
";
            var parsedRole = AiPromptAssistantForm.ExtractReplyOffline(roleReply);
            Assert.True(parsedRole.Ok);
            Assert.Equal("role_blocks", parsedRole.ApplyKind);
            Assert.Single(parsedRole.RoleItems);
            Assert.Equal("MwOven", parsedRole.RoleItems[0].Layer);
            Assert.Equal("F_StartOvenPid", parsedRole.RoleItems[0].Func);
            Assert.Contains("75.0", parsedRole.RoleItems[0].ProposedPythonBody);

            const string applyReply = "Use:\n# === PSB_APPLY_START ===\nval = 42\n# === PSB_APPLY_END ===\n";
            var parsedSnippet = AiPromptAssistantForm.ExtractReplyOffline(applyReply);
            Assert.True(parsedSnippet.Ok);
            Assert.Equal("snippet", parsedSnippet.ApplyKind);
            Assert.Equal("val = 42", parsedSnippet.ExtractedCode);
        }

        [Fact]
        public void PythonEditorForm_TestApplyAiCode_ReplacesOrInsertsCode()
        {
            using var form = new PythonEditorForm(null, false, "x = 1\n");
            form.Test_ApplyAiCode("x = 2\ny = 3\n", replaceAll: true);
            Assert.Contains("y = 3", form.PythonCode);
            Assert.DoesNotContain("x = 1", form.PythonCode);
        }

        [Fact]
        public void AiPromptAssistantForm_GoalSummaryPreview_And_MultilineStorage_Work()
        {
            Assert.Equal("PID tuning", AiPromptAssistantForm.FormatGoalPreview("PID tuning"));
            Assert.Equal("Line 1 goal  (+2 lines)", AiPromptAssistantForm.FormatGoalPreview("Line 1 goal\nDetail A\nDetail B"));

            using var dlg = new AiPromptAssistantForm(() => "pass", () => 1, "", 5.0, "", "", "");
            dlg.SetGoalText("Implement safety interlock\n- Cut heater if > 260C\n- Set error_code = 2");
            Assert.Equal("Implement safety interlock  (+2 lines)", dlg.GoalPreviewText);
            Assert.Contains("Set error_code = 2", dlg.CurrentGoalText);
        }

        [Fact]
        public void AiPromptAssistantForm_ValidateReplyOffline_PopulatesCleanExtractedPreview()
        {
            const string noisyReply = "Here is the code you asked for:\n```python\nx = 10\ny = x * 2\n```\nHope this helps!";
            using var dlg = new AiPromptAssistantForm(() => "pass", () => 15, "", 5.0, "", "", "");
            var parsed = dlg.ApplyOfflineValidationForTest(noisyReply);
            Assert.True(parsed.Ok);
            Assert.Equal("snippet", parsed.ApplyKind);
            Assert.DoesNotContain("Here is the code", dlg.ExtractedPreviewText);
            Assert.DoesNotContain("```", dlg.ExtractedPreviewText);
            Assert.Contains("x = 10", dlg.ExtractedPreviewText);
            Assert.Contains("y = x * 2", dlg.ExtractedPreviewText);
        }

        [Fact]
        public void AiPromptAssistantForm_FollowsI18nLanguageMode_EnAndZh()
        {
            string prev = I18n.CurrentLanguage;
            try
            {
                I18n.SetLanguage("en");
                Assert.Equal("en", AiPromptAssistantForm.ResolveDefaultPromptLanguage());
                using var dlgEn = new AiPromptAssistantForm(() => "pass", () => 1, "", 5.0, "", "", "");
                Assert.Equal("en", dlgEn.SelectedPromptLanguage);

                I18n.SetLanguage("zh");
                Assert.Equal("zh", AiPromptAssistantForm.ResolveDefaultPromptLanguage());
                using var dlgZh = new AiPromptAssistantForm(() => "pass", () => 1, "", 5.0, "", "", "");
                Assert.Equal("zh", dlgZh.SelectedPromptLanguage);
            }
            finally
            {
                I18n.SetLanguage(prev);
            }
        }
    }
}
