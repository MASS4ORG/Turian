using Silk.NET.Input;

namespace Turian.Editor.CLI;

/// <summary>
/// The input events of a <c>playmode --input</c> file, by frame: a JSON array of <c>tap</c>, <c>drag</c>, <c>key</c>
/// raw <c>touch</c>, and <c>text</c> entries, positions in output pixels. A release is <c>frames</c> frames after its press.
/// </summary>
sealed class InputScript
{
    readonly Dictionary<int, List<Action<BufferedInputSource>>> events = [];

    /// <summary>Reads and validates a script for a run of <paramref name="frameCount"/> frames.</summary>
    /// <param name="json">The file's text.</param>
    /// <param name="frameCount">The frames the run ticks; the first one is frame 1.</param>
    /// <returns>The script.</returns>
    /// <exception cref="InvalidDataException">An entry is malformed or falls outside the run.</exception>
    public static InputScript Parse(string json, int frameCount)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The input script is not valid JSON: {ex.Message}", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("The input script must be a JSON array of events.");
            }

            var script = new InputScript();
            var index = 0;
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                try
                {
                    script.Read(entry, index, frameCount);
                }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or FormatException)
                {
                    throw new InvalidDataException($"Input script entry {index + 1} {entry.GetRawText()}: {ex.Message}", ex);
                }

                index++;
            }

            return script;
        }
    }

    /// <summary>Pushes the events of <paramref name="frame"/> into <paramref name="input"/>, before that frame ticks.</summary>
    /// <param name="frame">The frame about to run, starting at 1.</param>
    /// <param name="input">The session's input.</param>
    public void Apply(int frame, BufferedInputSource input)
    {
        foreach (var push in events.GetValueOrDefault(frame) ?? [])
        {
            push(input);
        }
    }

    void Read(JsonElement entry, int index, int frameCount)
    {
        var names = entry.EnumerateObject().Select(static p => p.Name).ToList();
        var kinds = names.Where(static name => name is "tap" or "drag" or "key" or "touch" or "text").ToList();
        if (kinds.Count != 1)
        {
            throw new InvalidDataException("needs exactly one of tap, drag, key, touch or text.");
        }

        var kind = kinds[0];
        string[] allowed = kind == "touch" ? ["frame", kind, "id", "at"] :
            kind == "text" ? ["frame", kind] : ["frame", kind, "frames"];
        if (names.FirstOrDefault(name => !allowed.Contains(name)) is { } unknown)
        {
            throw new InvalidDataException($"unknown field '{unknown}'.");
        }

        var frame = Number(entry, "frame", 1, frameCount);
        if (kind == "text")
        {
            var text = entry.GetProperty(kind).GetString()
                ?? throw new InvalidDataException("text must be a string.");
            Add(frame, input => input.TypeText(text));
            return;
        }
        if (kind == "touch")
        {
            ReadTouch(entry, frame);
            return;
        }

        var held = entry.TryGetProperty("frames", out _)
            ? Number(entry, "frames", kind == "drag" ? 2 : 1, frameCount)
            : kind == "drag" ? 10 : 1;
        if (frame + held > frameCount)
        {
            throw new InvalidDataException($"releases at frame {frame + held}, past --frames {frameCount}.");
        }

        // Negative ids cannot collide with the ids raw touch entries choose.
        var finger = -1 - index;
        var value = entry.GetProperty(kind);
        if (kind == "key")
        {
            ReadKey(value, frame, held);
        }
        else if (kind == "tap")
        {
            var at = Position(value);
            Add(frame, input => input.PushTouchDown(finger, at));
            Add(frame + held, input => input.PushTouchUp(finger));
        }
        else
        {
            ReadDrag(value, finger, frame, held);
        }
    }

    void ReadKey(JsonElement value, int frame, int held)
    {
        var name = value.GetString();
        if (!Enum.TryParse<Key>(name, ignoreCase: true, out var key) || !Enum.IsDefined(key))
        {
            throw new InvalidDataException($"unknown key '{name}'.");
        }

        Add(frame, input => input.PushKeyDown(key));
        Add(frame + held, input => input.PushKeyUp(key));
    }

    void ReadDrag(JsonElement value, int finger, int frame, int held)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 2)
        {
            throw new InvalidDataException("drag needs two positions, [[x,y],[x,y]].");
        }

        var (from, to) = (Position(value[0]), Position(value[1]));
        Add(frame, input => input.PushTouchDown(finger, from));
        for (var step = 1; step < held; step++)
        {
            var at = Vector2.Lerp(from, to, held == 2 ? 1f : (float)step / (held - 1));
            Add(frame + step, input => input.PushTouchMove(finger, at));
        }

        Add(frame + held, input => input.PushTouchUp(finger));
    }

    void ReadTouch(JsonElement entry, int frame)
    {
        var phase = entry.GetProperty("touch").GetString();
        var id = Number(entry, "id", 0, int.MaxValue);
        if (phase == "up")
        {
            Add(frame, input => input.PushTouchUp(id));
            return;
        }

        if (phase is not ("down" or "move"))
        {
            throw new InvalidDataException("touch must be down, move or up.");
        }

        var at = Position(entry.TryGetProperty("at", out var value)
            ? value
            : throw new InvalidDataException($"touch {phase} needs 'at'."));
        Add(frame, phase == "down"
            ? input => input.PushTouchDown(id, at)
            : input => input.PushTouchMove(id, at));
    }

    static int Number(JsonElement entry, string name, int min, int max) =>
        entry.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) && number >= min && number <= max
            ? number
            : throw new InvalidDataException($"'{name}' must be a whole number from {min} to {max}.");

    static Vector2 Position(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 2
            ? new Vector2(value[0].GetSingle(), value[1].GetSingle())
            : throw new InvalidDataException("a position is [x,y].");

    void Add(int frame, Action<BufferedInputSource> push)
    {
        if (!events.TryGetValue(frame, out var list))
        {
            events[frame] = list = [];
        }

        list.Add(push);
    }
}
