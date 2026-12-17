using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

/// <summary>
/// 针对内置词库的回归测试：词库里部分词组的多音字被标成冷僻异读，
/// 按日常正确拼音也必须能查到这些常用词。
/// </summary>
public class RealLexiconCommonWordsTests
{
    // 词库加载较重（40 万条），整类共享一个实例，避免每个用例重复解压加载。
    private static readonly PinyinLexicon Lexicon = PinyinLexicon.LoadEmbedded();

    [Theory]
    [InlineData("danshi", "但是")]
    [InlineData("ruguo", "如果")]
    [InlineData("jiushi", "就是")]
    [InlineData("ziji", "自己")]
    [InlineData("shouji", "手机")]
    [InlineData("zhidao", "知道")]
    [InlineData("gongzuo", "工作")]
    [InlineData("shenghuo", "生活")]
    [InlineData("pengyou", "朋友")]
    [InlineData("xiexie", "谢谢")]
    [InlineData("aini", "爱你")]
    [InlineData("xiangni", "想你")]
    [InlineData("haoma", "好吗")]
    [InlineData("zhaowo", "找我")]
    public void CommonWord_FoundByCorrectPinyin(string pinyin, string expected)
    {
        var engine = new PinyinEngine(Lexicon);

        var result = engine.Query(pinyin, 120);

        Assert.Contains(result.Candidates, candidate => candidate.Text == expected);
    }

    [Theory]
    [InlineData("gongbaojiding", "宫保鸡丁")]
    [InlineData("fanqiechaodan", "番茄炒蛋")]
    [InlineData("lanzhoulamian", "兰州拉面")]
    [InlineData("xihucuyu", "西湖醋鱼")]
    [InlineData("tangculiji", "糖醋里脊")]
    [InlineData("duojiaoyutou", "剁椒鱼头")]
    public void DishWord_FoundByPinyin(string pinyin, string expected)
    {
        var engine = new PinyinEngine(Lexicon);

        var result = engine.Query(pinyin, 120);

        Assert.Contains(result.Candidates, candidate => candidate.Text == expected);
    }
}
