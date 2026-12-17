namespace FileSynchronizer.UI.Common;

/// <summary>A value with its Polish label, for ComboBoxes bound with SelectedValuePath="Value".</summary>
public sealed record EnumOption<T>(T Value, string Label) where T : struct, Enum;
