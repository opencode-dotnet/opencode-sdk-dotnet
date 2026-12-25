using System.Text.Json;
using OpenCode.Playground.Hq.Features.Forms;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Playground.Hq.Tests.Features.Forms;

public sealed class FormDraftTests
{
    [Test]
    public async Task ToReply_Should_Send_The_Chosen_Option_And_Values_In_Option_Order()
    {
        var formats = new FormMultiselectField { Key = "formats", Options = [Option("csv"), Option("pdf"), Option("xml")] };
        var draft = new FormDraft(Form(new FormStringField { Key = "archive", Options = [Option("yes"), Option("no")] }, formats));
        draft.SetText("archive", "no");
        draft.Toggle(formats, "xml");
        draft.Toggle(formats, "csv");
        draft.Toggle(formats, "pdf");
        draft.Toggle(formats, "pdf");
        var reply = draft.ToReply();

        await Assert.That(reply.Answer["archive"]).IsEqualTo(FormValue.FromText("no"));
        await Assert.That(reply.Answer["formats"].TextList).IsEquivalentTo(["csv", "xml"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ToReply_Should_Send_A_Custom_Answer_As_Typed()
    {
        var draft = new FormDraft(Form(new FormStringField { Key = "name", Options = [Option("preset")], Custom = true }));
        draft.SetText("name", "  My own answer\n");

        await Assert.That(draft.ToReply().Answer["name"]).IsEqualTo(FormValue.FromText("  My own answer\n"));
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Answerable_Should_Refuse_A_Link_And_An_Unknown_Field(bool link)
    {
        IFormField field = link ? new FormExternalField { Key = "link", Url = "link" } : new UnknownFormField("color", JsonElement.Parse("""{"type":"color"}"""));
        var draft = new FormDraft(Form(new FormStringField { Key = "name" }, field));

        await Assert.That(draft.Answerable).IsFalse();
    }

    [Test]
    public async Task ShowsTextBox_Should_Hide_It_For_Options_Without_Custom()
    {
        await Assert.That(FormDraft.ShowsTextBox(new FormStringField { Key = "name", Options = [Option("preset")] })).IsFalse();
    }

    [Test]
    public async Task Answerable_Should_Accept_Text_Choice_Number_And_Yes_No_Fields()
    {
        var draft = new FormDraft(Form(new FormStringField { Key = "name" }, new FormMultiselectField { Key = "count", Options = [Option("1")] },
            new FormNumberField { Key = "ratio" }, new FormIntegerField { Key = "port" }, new FormBooleanField { Key = "secure" }));

        await Assert.That(draft.Answerable).IsTrue();
    }

    [Test]
    [Arguments(null, false)]
    [Arguments(0, false)]
    [Arguments(1, true)]
    public async Task ShowsTextBox_Should_Show_It_Without_Options_Or_With_Custom(int? count, bool custom)
    {
        var field = new FormStringField { Key = "name", Options = count is null ? null : [.. Enumerable.Range(0, count.Value).Select(static _ => Option("preset"))], Custom = custom };

        await Assert.That(FormDraft.ShowsTextBox(field)).IsTrue();
    }

    [Test]
    public async Task IsText_Should_Mark_Only_The_Selected_Option()
    {
        var draft = new FormDraft(Form(new FormStringField { Key = "name", Options = [Option("preset")] }));
        draft.SetText("name", "preset");

        await Assert.That(draft.IsText("name", "preset")).IsTrue();
        await Assert.That(draft.IsText("name", "other")).IsFalse();
        draft.SetText("name", "other");
        await Assert.That(draft.IsText("name", "preset")).IsFalse();
        await Assert.That(draft.IsText("name", "other")).IsTrue();
    }

    [Test]
    public async Task CustomTextOf_Should_Clear_The_Text_Box_When_An_Option_Is_Chosen()
    {
        var field = new FormStringField { Key = "name", Options = [Option("preset")], Custom = true };
        var draft = new FormDraft(Form(field));
        draft.SetText("name", "my name");
        await Assert.That(draft.CustomTextOf(field)).IsEqualTo("my name");
        draft.SetText("name", "preset");
        await Assert.That(draft.CustomTextOf(field)).IsEmpty();
    }

    [Test]
    public async Task ToReply_Should_Send_The_Defaults_And_Leave_Out_What_Has_No_Answer()
    {
        var draft = new FormDraft(Form(new FormStringField { Key = "name", Default = "app" }, new FormNumberField { Key = "ratio", Default = 0.5 },
            new FormIntegerField { Key = "port", Default = 8080 }, new FormBooleanField { Key = "secure", Default = false },
            new FormMultiselectField { Key = "formats", Options = [Option("csv"), Option("pdf")], Default = ["pdf"] },
            new FormStringField { Key = "empty" }, new FormBooleanField { Key = "unasked" }));
        draft.SetNumber("ratio", "0.25");
        draft.SetNumber("port", "");
        var answer = draft.ToReply().Answer;

        await Assert.That(answer.Keys).IsEquivalentTo(["name", "ratio", "secure", "formats"], CollectionOrdering.Matching);
        await Assert.That(answer["name"]).IsEqualTo(FormValue.FromText("app"));
        await Assert.That(answer["ratio"]).IsEqualTo(FormValue.FromNumber(0.25));
        await Assert.That(answer["secure"]).IsEqualTo(FormValue.FromBoolean(false));
        await Assert.That(answer["formats"].TextList).IsEquivalentTo(["pdf"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ShownFields_Should_Follow_The_Answers_And_Hide_What_Depends_On_A_Hidden_Field()
    {
        var draft = new FormDraft(Form(new FormBooleanField { Key = "deploy" }, new FormIntegerField { Key = "port", When = [When("deploy", FormWhenOp.Eq, FormWhenValue.FromBoolean(true))] },
            new FormStringField { Key = "why", When = [When("port", FormWhenOp.Neq, FormWhenValue.FromNumber(443))] }));
        await Assert.That(Shown(draft)).IsEqualTo("deploy");
        draft.Set("deploy", FormValue.FromBoolean(true));
        await Assert.That(Shown(draft)).IsEqualTo("deploy port");
        draft.SetNumber("port", "80");
        draft.SetText("why", "legacy");
        await Assert.That(Shown(draft)).IsEqualTo("deploy port why");
        draft.SetNumber("port", "443");
        await Assert.That(Shown(draft)).IsEqualTo("deploy port");
        draft.SetNumber("port", "80");
        draft.Set("deploy", FormValue.FromBoolean(false));
        await Assert.That(Shown(draft)).IsEqualTo("deploy");
        await Assert.That(draft.ToReply().Answer.Keys).IsEquivalentTo(["deploy"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ShownFields_Should_Compare_A_Condition_With_Text_And_With_Each_Choice()
    {
        var formats = new FormMultiselectField { Key = "formats", Options = [Option("csv"), Option("pdf")] };
        var draft = new FormDraft(Form(new FormStringField { Key = "kind", Default = "export" }, formats,
            new FormStringField { Key = "separator", When = [When("kind", FormWhenOp.Eq, FormWhenValue.FromText("export")), When("formats", FormWhenOp.Eq, FormWhenValue.FromText("csv"))] }));
        await Assert.That(Shown(draft)).IsEqualTo("kind formats");
        draft.Toggle(formats, "pdf");
        draft.Toggle(formats, "csv");

        await Assert.That(Shown(draft)).IsEqualTo("kind formats separator");
    }

    private static string Shown(FormDraft draft) => string.Join(' ', draft.ShownFields().Select(static field => field.Key));
    private static FormWhen When(string key, FormWhenOp op, FormWhenValue value) => new() { Key = key, Op = op, Value = value };
    private static FormOption Option(string value) => new() { Label = value, Value = value };
    private static FormInfo Form(params IFormField[] fields) => new() { Id = "frm_1", SessionId = "ses_1", Title = "Export", Fields = fields };
}
