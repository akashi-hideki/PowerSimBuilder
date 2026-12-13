// PowerSimBuilder.Tests/RoleFunctionAssistantTests.cs
using System.Collections.Generic;
using PowerSimBuilder.ComponentEdit;
using Xunit;

namespace PowerSimBuilder.Tests
{
    public class RoleFunctionAssistantTests
    {
        [Fact]
        public void ParseRoleFunctionsFromSource_ExtractsMarkersGlobalsAndStubStatus()
        {
            const string src = @"
GLOBAL_VARIABLES = {
    ""oven_current_temp"": 25,
    ""heater_top_duty"": 0,
}

class MwOvenController:
    def F_StartOvenPid(self):
        # STABLE_USER_CODE_START:MwOven.F_StartOvenPid
        return 0
        # STABLE_USER_CODE_END:MwOven.F_StartOvenPid

    def F_SetTopHeaterDuty(self):
        # STABLE_USER_CODE_START:MwOven.F_SetTopHeaterDuty
        self.globals[""heater_top_duty""] = 80
        return 0
        # STABLE_USER_CODE_END:MwOven.F_SetTopHeaterDuty
";
            var (funcs, globals) = RoleFunctionAssistantForm.ParseRoleFunctionsFromSource(src);
            Assert.Equal(2, globals.Count);
            Assert.Contains("oven_current_temp", globals);
            Assert.Contains("heater_top_duty", globals);

            Assert.Equal(2, funcs.Count);
            Assert.Equal("MwOven", funcs[0].Layer);
            Assert.Equal("F_StartOvenPid", funcs[0].Func);
            Assert.Equal("stub", funcs[0].Status);

            Assert.Equal("F_SetTopHeaterDuty", funcs[1].Func);
            Assert.Equal("implemented", funcs[1].Status);
        }

        [Fact]
        public void PythonEditorForm_ShowsRoleAssistantButton_OnlyWhenMarkersExist()
        {
            using var plainForm = new PythonEditorForm(null, false, "def foo():\n    return 1\n");
            plainForm.Test_UpdateRegisterSnippetAvailability();
            Assert.False(plainForm.Test_BtnRegisterSnippetVisible);
            Assert.False(plainForm.Test_BtnRoleAssistantVisible);

            const string roleCode = @"
class MwOvenController:
    def F_StartOvenPid(self):
        # STABLE_USER_CODE_START:MwOven.F_StartOvenPid
        return 0
        # STABLE_USER_CODE_END:MwOven.F_StartOvenPid
";
            using var roleForm = new PythonEditorForm(null, false, roleCode);
            roleForm.Test_UpdateRegisterSnippetAvailability();
            Assert.True(roleForm.Test_BtnRegisterSnippetVisible);
            Assert.True(roleForm.Test_BtnRoleAssistantVisible);
        }

        [Fact]
        public void RoleFunctionAssistantForm_FormatSourceBadge_And_ApplyScanJsonResult_Work()
        {
            Assert.Equal("XML: [Found] a.xml", RoleFunctionAssistantForm.FormatSourceBadge("XML", "found", "a.xml"));
            Assert.Equal("XML: [Relocated] a.xml", RoleFunctionAssistantForm.FormatSourceBadge("XML", "relocated", "a.xml"));
            Assert.Equal("C Src: [Missing] none", RoleFunctionAssistantForm.FormatSourceBadge("C Src", "missing", "none"));

            const string src = @"
GLOBAL_VARIABLES = { ""heater_top_duty"": 0 }
class MwOvenController:
    def F_StartOvenPid(self):
        # STABLE_USER_CODE_START:MwOven.F_StartOvenPid
        return 0
        # STABLE_USER_CODE_END:MwOven.F_StartOvenPid
    def F_CheckOvenOverheat(self):
        # STABLE_USER_CODE_START:MwOven.F_CheckOvenOverheat
        return 0
        # STABLE_USER_CODE_END:MwOven.F_CheckOvenOverheat
";
            using var form = new RoleFunctionAssistantForm(() => src, "", "MwOven", "F_CheckOvenOverheat");
            const string scanJson = @"{
                ""xml"": { ""status"": ""relocated"", ""expected_path"": ""C:/old/x.xml"", ""resolved_path"": ""C:/new/x.xml"" },
                ""c_sources"": { ""status"": ""found"", ""c_file_count"": 2, ""file_count"": 4 },
                ""functions"": [
                    { ""layer"": ""MwOven"", ""func"": ""F_StartOvenPid"", ""py_status"": ""stub"", ""c_status"": ""c_stub"", ""c_reason"": ""trivial return stub only"" },
                    { ""layer"": ""MwOven"", ""func"": ""F_CheckOvenOverheat"", ""py_status"": ""stub"", ""c_status"": ""c_implemented"", ""c_reason"": ""C implementation detected"", ""c_file"": ""oven.c"", ""c_line"": 12, ""candidate_python"": ""return 0"" }
                ]
            }";
            form.ApplyScanJsonResult(scanJson);
            Assert.Equal("relocated", form.XmlResolvedStatus);
            Assert.Equal("found", form.CResolvedStatus);
            Assert.Equal("c_stub", form.Items[0].CStatus);
            Assert.Equal("c_implemented", form.Items[1].CStatus);
        }

        [Fact]
        public void RoleTempPreviewForm_DefaultsCheckedOnlyForSafeCConversions()
        {
            const string batchJson = @"{
                ""items"": [
                    { ""layer"": ""MwOven"", ""func"": ""F_CheckOvenOverheat"", ""py_status"": ""stub"", ""c_status"": ""c_implemented"", ""c_body"": ""ctx->data.x=1;"", ""proposed_python"": ""self.globals[\""x\""] = 1\nreturn 0"", ""source_kind"": ""c_convert"", ""protected"": false, ""syntax_ok"": true, ""apply_default"": true, ""note"": ""ok"" },
                    { ""layer"": ""MwOven"", ""func"": ""F_SetTopHeaterDuty"", ""py_status"": ""implemented"", ""c_status"": ""c_implemented"", ""c_body"": ""ctx->data.y=2;"", ""proposed_python"": ""self.globals[\""y\""] = 2\nreturn 0"", ""source_kind"": ""c_protected"", ""protected"": true, ""syntax_ok"": true, ""apply_default"": false, ""note"": ""protected"" },
                    { ""layer"": ""MwOven"", ""func"": ""F_StartOvenPid"", ""py_status"": ""stub"", ""c_status"": ""c_stub"", ""c_body"": ""return 0;"", ""proposed_python"": """", ""source_kind"": ""c_stub_skipped"", ""protected"": false, ""syntax_ok"": false, ""apply_default"": false, ""note"": ""stub"" }
                ]
            }";
            var items = RoleTempPreviewForm.ParseBatchJson(batchJson);
            Assert.Equal(3, items.Count);

            using var dlg = new RoleTempPreviewForm("C Import", items);
            var checkedItems = dlg.GetCheckedItems();
            Assert.Single(checkedItems);
            Assert.Equal("F_CheckOvenOverheat", checkedItems[0].Func);

            dlg.UncheckAll();
            Assert.Empty(dlg.GetCheckedItems());

            dlg.CheckAllSafe();
            Assert.Single(dlg.GetCheckedItems());
            Assert.Equal("F_CheckOvenOverheat", dlg.GetCheckedItems()[0].Func);

            // Temp .py preview script preserves STABLE_USER_CODE markers cleanly
            var tempText = RoleTempPreviewForm.BuildTempPyFileText(items, "unit_test");
            Assert.Contains("# STABLE_USER_CODE_START:MwOven.F_CheckOvenOverheat", tempText);
            Assert.Contains("return 0", tempText);
        }

        [Fact]
        public void RoleFunctionAssistantForm_MatchesFilter_FiltersByLayerAndKeyword()
        {
            var item1 = new RoleFunctionAssistantForm.RoleFunctionItem
            {
                Layer = "MwOven",
                Func = "F_SetTopHeaterDuty",
                Status = "stub",
                CStatus = "c_implemented",
                Description = "Top heater PWM"
            };
            var item2 = new RoleFunctionAssistantForm.RoleFunctionItem
            {
                Layer = "DriverInput",
                Func = "F_OnDoorOpen",
                Status = "implemented",
                CStatus = "c_stub",
                Description = "Safety door open"
            };

            Assert.True(RoleFunctionAssistantForm.MatchesFilter(item1, stubsOnly: true, layerFilter: "(All Layers)", searchText: "heater"));
            Assert.False(RoleFunctionAssistantForm.MatchesFilter(item2, stubsOnly: true, layerFilter: "(All Layers)", searchText: ""));
            Assert.False(RoleFunctionAssistantForm.MatchesFilter(item1, stubsOnly: false, layerFilter: "DriverInput", searchText: ""));
            Assert.True(RoleFunctionAssistantForm.MatchesFilter(item2, stubsOnly: false, layerFilter: "DriverInput", searchText: "door"));
        }
    }
}
