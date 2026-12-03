using System.Text.Json;
using KaraokeFilmMaker.Application.Ai;
using KaraokeFilmMaker.Domain.Lyrics;

namespace KaraokeFilmMaker.Application.Tests;

public class LyricQueryCacheTests
{
    [Fact]
    public void DefaultAndExplicitPageShareResultOnlyWithinOneSnapshotAndTurn()
    {
        LyricLine line=new(Guid.NewGuid(),"original",AnnotationType.None,null,null,default,[],ReviewState.Unreviewed,null);
        var doc=new LyricDocument(LyricLanguage.English,Enumerable.Repeat(line,25).ToArray());
        var cache=new LyricQueryCache();
        JsonElement Read(LyricQueryCache source,LyricDocument document,string query)=>
            JsonSerializer.SerializeToElement(source.Read(document,JsonDocument.Parse(query).RootElement));
        var first=Read(cache,doc,"{}");
        Assert.Equal(21,first.GetProperty("nextStartLine").GetInt32());
        Assert.False(first.GetProperty("lines")[0].TryGetProperty("units",out _));
        Assert.Equal(first.GetProperty("queryId").GetInt32(),Read(cache,doc,"{\"count\":20,\"startLine\":1}").GetProperty("previousQuery").GetInt32());
        var selected=Read(cache,doc,"{\"lineNumbers\":[25,2],\"view\":\"units\"}").GetProperty("lines");
        Assert.Equal(25,selected[0].GetProperty("lineNumber").GetInt32());
        Assert.True(selected[1].TryGetProperty("units",out _));
        var edited=doc with {Lines=[line with {PrimaryText="edited"}]};
        Assert.Equal("edited",Read(cache,edited,"{}").GetProperty("lines")[0].GetProperty("text").GetString());
        Assert.True(Read(new(),edited,"{}").TryGetProperty("lines",out _));
    }
}
