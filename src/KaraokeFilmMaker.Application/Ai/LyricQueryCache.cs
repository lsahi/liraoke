using System.Text.Json;
using KaraokeFilmMaker.Domain.Lyrics;

namespace KaraokeFilmMaker.Application.Ai;

// Each bridge owns one cache. A repeated result can be referenced only within the same model turn.
public sealed class LyricQueryCache
{
    private LyricDocument? snapshot;
    private readonly Dictionary<string,int> delivered = [];
    private int sequence;

    public object Read(LyricDocument document, JsonElement args)
    {
        if (!ReferenceEquals(snapshot, document))
        {
            delivered.Clear();
            snapshot = document;
        }
        int total = document.Lines.Count;
        string view = args.TryGetProperty("view", out var v) ? v.GetString()! : "summary";
        int start = args.TryGetProperty("startLine", out var s) ? s.GetInt32() : 1;
        int count = args.TryGetProperty("count", out var c) ? c.GetInt32() : 20;
        bool explicitLines = args.TryGetProperty("lineNumbers", out var list);
        if (explicitLines && (args.TryGetProperty("startLine", out _) || args.TryGetProperty("count", out _)))
            throw new InvalidOperationException("lineNumbers 与范围参数互斥。");
        int[] numbers = explicitLines ? list.EnumerateArray().Select(n => n.GetInt32()).Distinct().ToArray()
            : Enumerable.Range(start, Math.Max(0, Math.Min(total - start + 1, count))).ToArray();
        if (numbers.Any(n => n < 1 || n > total)) throw new InvalidOperationException($"歌词行号超出范围，共 {total} 行。");
        string key = $"{view}/{explicitLines}/{string.Join(",",numbers)}";
        if (delivered.TryGetValue(key,out var previous)) return new { cached=true,previousQuery=previous,total };
        var rows = new List<object>();
        int bytes = 0;
        foreach (int number in numbers)
        {
            var line = document.Lines[number-1];
            var row = new Dictionary<string,object?> { ["lineNumber"]=number, ["id"]=line.Id, ["text"]=line.PrimaryText };
            if (view is "readings" or "units")
            {
                row["reading"]=line.ReadingText;
                row["reviewStatus"]=line.AiReadingReview?.Status;
                row["roles"]=line.RoleIds;
                row["units"]=line.Units.Select(u => view=="readings" ? (object)u.Reading :
                    new { u.Id,u.Reading,u.DisplayRanges,start=u.Timing.Start.TotalSeconds,end=u.Timing.End.TotalSeconds,u.RoleIds,u.IsConfirmed,u.IsAutoTimed }).ToArray();
            }
            int size=JsonSerializer.SerializeToUtf8Bytes(row).Length;
            if(rows.Count>0 && bytes+size>18000) break;
            if(size>100000)throw new InvalidOperationException($"第 {number} 行明细过长，请改读 summary 或 readings。");
            rows.Add(row);
            bytes+=size;
        }
        int queryId=++sequence;
        delivered[key]=queryId;
        int? nextStartLine=!explicitLines && rows.Count>0 && numbers[rows.Count-1]<total ? numbers[rows.Count-1]+1 : null;
        return new {queryId,total,returned=rows.Count,lines=rows,nextStartLine,
            remainingLineNumbers=explicitLines?numbers.Skip(rows.Count).ToArray():[]};
    }
}
