using CommunityToolkit.Mvvm.ComponentModel;

namespace HandwritingIme.App.ViewModels;

/// <summary>符号面板顶部分类导航的一项：分类名 + 对应符号页索引 + 选中态。</summary>
public sealed partial class SymbolCategoryItem : ObservableObject
{
    public SymbolCategoryItem(string text, int index)
    {
        Text = text;
        Index = index;
    }

    public string Text { get; }

    public int Index { get; }

    /// <summary>由 ViewModel 同步当前分类；XAML 直接绑定它绘制选中态，避免跨模板查找祖先 DataContext。</summary>
    [ObservableProperty]
    private bool isSelected;
}
