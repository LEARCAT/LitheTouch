using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class UserPinyinDictionaryTests
{
    [Fact]
    public void RecordCommit_AccumulatesAndPersists()
    {
        var directory = Path.Combine(Path.GetTempPath(), "HandwritingImeTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "user-pinyin.json");

        try
        {
            var dictionary = new UserPinyinDictionary(path);
            dictionary.RecordCommit("你好", "ni hao");
            dictionary.RecordCommit("你好", "ni hao");
            dictionary.RecordCommit("自定义词", "zi ding yi ci");
            Assert.True(dictionary.Save());

            var reloaded = new UserPinyinDictionary(path);
            Assert.True(reloaded.Load());
            Assert.Equal(2, reloaded.GetCount("你好"));
            Assert.Equal(1, reloaded.GetCount("自定义词"));
            Assert.Equal(2, reloaded.Count);
            Assert.Equal("ni hao", reloaded.Snapshot().First(pair => pair.Key == "你好").Value.Pinyin);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Load_CorruptFile_FallsBackToEmpty()
    {
        var directory = Path.Combine(Path.GetTempPath(), "HandwritingImeTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "user-pinyin.json");

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, "{ not json");

            var dictionary = new UserPinyinDictionary(path);

            Assert.False(dictionary.Load());
            Assert.Equal(0, dictionary.Count);
            Assert.NotNull(dictionary.LastError);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void AddWord_OverwritesCountAndPinyin()
    {
        var dictionary = new UserPinyinDictionary();

        dictionary.RecordCommit("喵喵", string.Empty);
        dictionary.AddWord("喵喵", "miao miao", 5);

        Assert.Equal(5, dictionary.GetCount("喵喵"));
        Assert.Equal("miao miao", dictionary.Snapshot()[0].Value.Pinyin);
    }

    [Fact]
    public void Save_WithoutPath_ReturnsFalse()
    {
        var dictionary = new UserPinyinDictionary();

        Assert.False(dictionary.Save());
        Assert.True(dictionary.Load());
    }
}
