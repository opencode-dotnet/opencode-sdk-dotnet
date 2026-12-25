using System.Globalization;
using OpenCode.Sdk.Models;

namespace OpenCode.Playground.Hq.Features.Forms;

/// <summary>A person's answers to one form, built into the reply the server takes. As in upstream's form view, it starts with the defaults.</summary>
internal sealed class FormDraft
{
    private readonly Dictionary<string, FormValue?> _answers = [with(StringComparer.Ordinal)];

    public FormDraft(FormInfo form)
    {
        Form = form;
        foreach (var item in form.Fields.Where(static item => RulesOf(item) is not null))
        {
            Set(item.Key!, RulesOf(item)?.Default);
        }
    }

    public FormInfo Form { get; }
    public bool Answerable => Form.Fields.All(static item => RulesOf(item) is not null);
    public static bool ShowsTextBox(FormStringField field) => field.Options is null or { Count: 0 } || field.Custom == true;
    public string TextOf(string key) => _answers.GetValueOrDefault(key) is { Kind: FormValueKind.Text } answer ? answer.Text : string.Empty;
    public string NumberOf(string key) => _answers.GetValueOrDefault(key) is { Kind: FormValueKind.Number } answer ? answer.Number.ToString(CultureInfo.InvariantCulture) : string.Empty;
    public bool IsText(string key, string value) => TextOf(key) == value;
    public bool Is(string key, bool value) => _answers.GetValueOrDefault(key) == FormValue.FromBoolean(value);
    public string CustomTextOf(FormStringField field) =>
        field.Options?.Any(option => IsText(field.Key, option.Value)) == true ? string.Empty : TextOf(field.Key);
    public bool IsChosen(string key, string value) => _answers.GetValueOrDefault(key) is { Kind: FormValueKind.TextList } answer && answer.TextList.Contains(value, StringComparer.Ordinal);
    public void SetText(string key, string? text) => Set(key, string.IsNullOrEmpty(text) ? null : FormValue.FromText(text));
    public void SetNumber(string key, string? text) => Set(key, double.TryParse(text, CultureInfo.InvariantCulture, out var number) ? FormValue.FromNumber(number) : null);

    /// <summary>Takes an answer, or takes it back: the reply leaves out a field without one.</summary>
    public void Set(string key, FormValue? answer) => _answers[key] = answer;

    /// <summary>Adds or removes one choice; the choices keep the order of the options.</summary>
    public void Toggle(FormMultiselectField field, string value)
    {
        string[] chosen = [.. field.Options.Select(static option => option.Value).Where(option => IsChosen(field.Key, option) != (option == value))];
        Set(field.Key, chosen.Length == 0 ? null : FormValue.FromTextList(chosen));
    }

    /// <summary>The fields whose conditions hold. A condition on a field that is hidden or has no answer does not hold.</summary>
    public IReadOnlyList<IFormField> ShownFields()
    {
        var shown = new List<IFormField>();
        foreach (var item in Form.Fields.Where(item => RulesOf(item)?.When?.All(when => shown.Exists(earlier => earlier.Key == when.Key) && Holds(when)) ?? true))
        {
            shown.Add(item);
        }

        return shown;
    }

    public SessionFormReplyRequest ToReply() => new()
    {
        Answer = ShownFields().Where(item => _answers[item.Key!] is not null).ToDictionary(static item => item.Key!, item => _answers[item.Key!]!, StringComparer.Ordinal),
    };

    private bool Holds(FormWhen when)
    {
        var hit = when.Value.Kind switch
        {
            FormWhenValueKind.Text => IsText(when.Key, when.Value.Text) || IsChosen(when.Key, when.Value.Text),
            FormWhenValueKind.Number => _answers[when.Key] == FormValue.FromNumber(when.Value.Number),
            FormWhenValueKind.Boolean => Is(when.Key, when.Value.Boolean),
            FormWhenValueKind.Unknown or _ => false,
        };
        return _answers[when.Key] is not null && hit == (when.Op == FormWhenOp.Eq);
    }

    /// <summary>The conditions and the default of a field that HQ can show; null for a link or an unknown field.</summary>
    private static (IReadOnlyList<FormWhen>? When, FormValue? Default)? RulesOf(IFormField field) => field switch
    {
        FormStringField text => (text.When, text.Default is { Length: > 0 } value ? FormValue.FromText(value) : null),
        FormMultiselectField multi => (multi.When, multi.Default is { Count: > 0 } value ? FormValue.FromTextList(value) : null),
        FormNumberField number => (number.When, number.Default is { } value ? FormValue.FromNumber(value) : null),
        FormIntegerField integer => (integer.When, integer.Default is { } value ? FormValue.FromNumber(value) : null),
        FormBooleanField boolean => (boolean.When, boolean.Default is { } value ? FormValue.FromBoolean(value) : null),
        _ => null,
    };
}
