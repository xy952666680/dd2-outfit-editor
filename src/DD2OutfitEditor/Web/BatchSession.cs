using System.Globalization;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

public enum BatchFocus { Source, Target, Item }

public sealed record BatchComponentOption(BatchComponent Component, int Hits, string Role = "")
{
    public uint Id => Component.Id;
    public string? Name => Component.Name;
    /// <summary>下拉里的一行：名字 · 命中数 · 用法（主 / 子 / 主+子）。</summary>
    public string Label => (Name ?? ("#" + Id.ToString(CultureInfo.InvariantCulture))) + " · " + Hits +
                           (Role.Length == 0 ? "" : " · " + Role);
}

public sealed class BatchGroup
{
    public int Gid { get; init; }
    public string Name { get; init; } = "";
    public int MeshCount { get; init; }
    public bool On { get; set; }
}

public sealed class BatchItem
{
    public StyleRow Row { get; init; } = null!;
    public string Part { get; init; } = "";
    public IReadOnlyList<BatchRef> Refs { get; init; } = Array.Empty<BatchRef>();
    public bool On { get; set; }
    public string Key => Row.Style + "|" + Row.Gender + "|" + Part;
    public string ItemName => Row.Item;
    public bool HasName => !string.IsNullOrEmpty(Row.Item);
    public uint MatOrigId { get; init; }
    public string? MatOrigName { get; init; }
    public uint MatId { get; set; }
    public bool MatTouched { get; set; }
    public List<BatchGroup>? Groups { get; set; }
    public bool GroupsLoading { get; set; }
    public int GroupLoadVersion { get; set; }
    public bool MaskDirty { get; set; }
    public ulong Mask { get; set; }
}

/// <summary>
/// 批量替换会话的**薄视图**（第2批）：状态、扫描计划、应用逻辑全部归 <see cref="AppState"/> 的 Batch 切片
/// （`AppState.Batch.cs`）。本类只转发公开 API；提交统一走 `AppState.Changed`（`AppChange.Batch`），不再有自己的 Changed 事件。
/// 静态纯函数 <see cref="NavSpace"/> / <see cref="PosOfId"/> 转调 AppState。
/// </summary>
public sealed class BatchSession
{
    private readonly AppState _app;

    public BatchSession(AppState app) => _app = app;

    public bool Active => _app.BatchActive;
    public string Part => _app.Part;
    public string? Category => _app.Category;
    public string SrcGender => _app.SrcGender;
    public string? SrcCategory => _app.SrcCategory;
    public string DstGender => _app.DstGender;
    public StyleFilterState Filter => _app.Filter;
    public FilterScope SourceScope => _app.SourceScope;
    public bool CrossEquipLock => _app.CrossEquipLock;
    public string? DstCategory => _app.DstCategory;
    public string DstPart => _app.DstPart;
    public FilterScope TargetScope => _app.TargetScope;
    public string DstPartShown => _app.DstPartShown;
    public string? DstCategoryShown => _app.DstCategoryShown;
    public string DstGenderShown => _app.DstGenderShown;
    public uint? SrcId => _app.SrcId;
    public uint? DstId => _app.DstId;
    public int OpenIndex => _app.OpenIndex;
    public BatchFocus Focus => _app.Focus;
    public bool SrcCandsOpen => _app.SrcCandsOpen;
    public bool DstCandsOpen => _app.DstCandsOpen;
    public int FocusItem => _app.FocusItem;
    public int SrcHl => _app.SrcHl;
    public int DstHl => _app.DstHl;
    public string StatusKey => _app.StatusKey;
    public int StatusStyleCount => _app.StatusStyleCount;
    public int StatusRefCount => _app.StatusRefCount;
    public BatchComponent? SourceComponent => _app.SourceComponent;
    public BatchComponent? TargetComponent => _app.TargetComponent;
    public IReadOnlyList<BatchComponentOption> SourceComponents => _app.SourceComponents;
    public IReadOnlyList<BatchComponentOption> TargetComponents => _app.TargetComponents;
    public IReadOnlyList<BatchMaterial> TargetMaterials => _app.TargetMaterials;
    public IReadOnlyList<BatchItem> Items => _app.Items;
    public string PartLabel => _app.PartLabel;
    public bool CanEnter => _app.CanEnter;
    public IReadOnlyList<string> Parts => _app.Parts;
    public IReadOnlyList<string> Categories => _app.Categories;
    public PreviewSpec? Preview => _app.Preview;
    public bool ComponentFocused => _app.ComponentFocused;
    public bool TargetRowHighlighted => _app.TargetRowHighlighted;
    public bool HasSelection => _app.HasSelection;

    public void ApplyTargetFilterField(FilterField field, string? value) => _app.ApplyTargetFilterField(field, value);
    public void OnCrossEquipLockChanged() => _app.OnCrossEquipLockChanged();
    public IReadOnlyList<string> PartsOfCategory(string? category) => _app.PartsOfCategory(category);
    public void ApplyFilter(StyleFilterState filter) => _app.ApplyFilter(filter);
    public void ApplyFilterField(FilterField field, string? value) => _app.ApplyFilterField(field, value);
    public void SelectSource(uint id) => _app.SelectSource(id);
    public void SelectTarget(uint id) => _app.SelectTarget(id);
    public void ToggleItem(int index) => _app.ToggleItem(index);
    public void SetAll(bool on) => _app.SetAll(on);
    public void HighlightItem(int index, bool target = false) => _app.HighlightItem(index, target);
    public void HighlightComponent(bool target) => _app.HighlightComponent(target);
    public void StepItem(int delta) => _app.StepItem(delta);
    public void StepComponent(bool source, int delta) => _app.StepComponent(source, delta);
    public void ToggleSourceCands() => _app.ToggleSourceCands();
    public void ToggleTargetCands() => _app.ToggleTargetCands();
    public void CloseCands() => _app.CloseCands();
    public Task ToggleOpenAsync(int index) => _app.ToggleOpenAsync(index);
    public Task ApplyTargetMaskAsync() => _app.ApplyTargetMaskAsync();
    public Task EnsureGroupsAsync(int index) => _app.EnsureGroupsAsync(index);
    public void SetMaterial(int index, uint materialId) => _app.SetMaterial(index, materialId);
    public void ToggleGroup(int index, int gid, bool on) => _app.ToggleGroup(index, gid, on);
    public bool Enter() => _app.Enter();
    public void Exit() => _app.Exit();
    public void Reset() => _app.Reset();
    public bool Apply() => _app.Apply();
    public void RefreshImports() => _app.RefreshImports();
    public string DiffJson() => _app.DiffJson();
    public BatchPlan CurrentPlan() => _app.CurrentPlan();

    public static List<int> NavSpace(IReadOnlyList<BatchItem> items, bool checkedOnly) =>
        AppState.NavSpace(items, checkedOnly);

    public static int PosOfId(IReadOnlyList<BatchComponentOption> options, uint? id) =>
        AppState.PosOfId(options, id);
}
