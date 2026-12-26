using System.Text;
using System.Text.Json.Nodes;

namespace RetroDebug;

internal sealed class Workspace : IDisposable
{
    private Session? session;
    public bool Active => session != null;
    public void Dispose() { session?.Dispose(); session = null; }

    public Reply Run(string[] words)
    {
        try
        {
            var args = new Args(words[1..]);
            switch (words[0])
            {
                case "open":
                    if (Active) throw new InvalidOperationException("Session already open. Use close first or choose another --session.");
                    (session, var info) = Session.Open(args);
                    return new(info);
                case "close":
                    args.End();
                    Dispose();
                    return new(Json.Node(new { closed = true }));
                default:
                    if (session == null) throw new InvalidOperationException("Open a ROM first.");
                    return new(session.Execute(words[0], args));
            }
        }
        catch (Exception e) { return Reply.Failure(e); }
    }

    public Reply Script(TextReader input, Action<JsonNode?> emit)
    {
        int lineNo = 0;
        while (input.ReadLine() is { } line)
        {
            lineNo++;
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
            Reply reply;
            try { reply = Run(Split(line)); }
            catch (Exception e) { reply = Reply.Failure(e); }
            if (reply.Error != null) return reply with { Error = $"Line {lineNo}: {reply.Error}" };
            emit(reply.Result);
        }
        return new(null);
    }

    // No shell expansion, substitutions or implicit escaping of Windows paths.
    private static string[] Split(string line)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        char quote = '\0';
        bool started = false;
        foreach (var c in line)
        {
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                else word.Append(c);
            }
            else if (char.IsWhiteSpace(c))
            {
                if (started) words.Add(word.ToString());
                started = false;
                word.Clear();
            }
            else
            {
                started = true;
                if (c is '\'' or '"') quote = c;
                else word.Append(c);
            }
        }
        if (quote != '\0') throw new ArgumentException("Unclosed quotation mark.");
        if (started) words.Add(word.ToString());
        return words.ToArray();
    }
}
