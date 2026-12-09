using Netch.Models;

namespace Netch.Forms;

[Fody.ConfigureAwait(true)]
public class BindingForm : Form
{
    // validation actions
    private readonly Dictionary<Control, Func<string, bool>> _checkActions = new();
    private readonly Dictionary<Control, Action<Control>> _saveActions = new();

    protected void BindTextBox(TextBoxBase control, Func<string, bool> check, Action<string> save, object value)
    {
        BindTextBox<string>(control, check, save, value);
    }

    protected virtual void BindTextBox<T>(TextBoxBase control, Func<T, bool> check, Action<T> save, object value)
    {
        control.Text = value?.ToString() ?? string.Empty;
        _checkActions.Add(control,
            s =>
            {
                try
                {
                    return check(ParseValue<T>(s));
                }
                catch
                {
                    return false;
                }
            });

        _saveActions.Add(control, c => save(ParseValue<T>(((TextBoxBase)c).Text)));
    }

    private static T ParseValue<T>(string text)
    {
        var nullableType = Nullable.GetUnderlyingType(typeof(T));
        if (nullableType != null && string.IsNullOrWhiteSpace(text))
            return default;
        var type = nullableType ?? typeof(T);
        if (type == typeof(string))
            return (T)(object)text;
        return (T)(type.IsEnum
            ? Enum.Parse(type, text, true)
            : Convert.ChangeType(text.Trim(), type, System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Bind a chip-style value list to a string collection.</summary>
    protected void BindValueChips(ValueChipInput control, Action<List<string>> save, IEnumerable<string> values,
        Func<string, bool>? check = null)
    {
        control.SetValues(values);
        if (check != null)
            _checkActions.Add(control, s => check(s));
        _saveActions.Add(control, c => save([.. ((ValueChipInput)c).Values]));
    }

    /// <summary>Bind a fixed-choice multi-select drop-down to a string collection.</summary>
    protected void BindMultiSelect(MultiSelectDropDown control, Action<List<string>> save,
        IEnumerable<string> items, IEnumerable<string> selected)
    {
        control.SetItems(items, selected);
        _saveActions.Add(control, c => save([.. ((MultiSelectDropDown)c).SelectedItems]));
    }

    protected void BindCheckBox(CheckBox control, Action<bool> save, bool value)
    {
        control.Checked = value;
        _saveActions.Add(control, c => save(((CheckBox)c).Checked));
    }

    protected void BindSyncGlobalCheckBox(SyncGlobalCheckBox control, Action<bool?> save, bool? value, bool globalValue)
    {
        control.Value = value;
        control.GlobalValue = globalValue;
        _saveActions.Add(control, c => save(((SyncGlobalCheckBox)c).Value));
    }

    protected void BindNullableCheckBox(CheckBox control, Action<bool?> save, bool? value)
    {
        control.ThreeState = true;
        control.CheckState = value.HasValue ? value.Value ? CheckState.Checked : CheckState.Unchecked : CheckState.Indeterminate;
        _saveActions.Add(control, c => save(((CheckBox)c).CheckState switch
        {
            CheckState.Indeterminate => null,
            CheckState.Checked => true,
            _ => false
        }));
    }

    protected void BindRadioBox(RadioButton control, Action<bool> save, bool value)
    {
        control.Checked = value;
        _saveActions.Add(control, c => save(((RadioButton)c).Checked));
    }

    protected void BindListComboBox<T>(ComboBox comboBox, Action<T> save, IEnumerable<T> values, T value) where T : notnull
    {
        if (comboBox.DropDownStyle != ComboBoxStyle.DropDownList)
            throw new ArgumentOutOfRangeException();

        var choices = values.ToList();
        if (!choices.Contains(value))
            choices.Add(value);
        var tagItems = choices.Select(o => new TagItem<T>(o, o?.ToString() ?? string.Empty)).ToArray();
        comboBox.Items.AddRange(tagItems.Cast<object>().ToArray());

        comboBox.ValueMember = nameof(TagItem<T>.Value);
        comboBox.DisplayMember = nameof(TagItem<T>.Text);

        _saveActions.Add(comboBox, c => save(((TagItem<T>)((ComboBox)c).SelectedItem).Value));
        Load += (_, _) => { comboBox.SelectedItem = tagItems.SingleOrDefault(t => t.Value.Equals(value)); };
    }

    protected void BindComboBox(ComboBox control, Func<string, bool> check, Action<string> save, string value, object[]? values = null)
    {
        if (values != null)
            control.Items.AddRange(values);

        _checkActions.Add(control, check);
        _saveActions.Add(control, c => save(((ComboBox)c).Text));

        Load += (_, _) => { control.Text = value; };
    }

    protected List<Control> GetInvalidateValueControls()
    {
        return _checkActions.Keys.Where(c => !Validate(c)).ToList();
    }

    protected bool Validate(Control c)
    {
        if (!_checkActions.ContainsKey(c))
            throw new ArgumentException();

        return _checkActions[c](c.Text);
    }

    protected void SaveBinds()
    {
        foreach (var pair in _saveActions)
            pair.Value(pair.Key);
    }
}