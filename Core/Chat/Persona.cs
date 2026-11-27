using Phuoc_AI.Core.Rag;

namespace Phuoc_AI.Core.Chat
{
    /// <summary>
    /// Who the bot speaks as: the person's name and how they talk (Persona.md).
    /// The voice file is re-read when it changes, so edits apply on the next message.
    /// </summary>
    public class Persona(string name, string voicePath)
    {
        private readonly Lock _lock = new();
        private DateTime _loadedWriteTime;
        private string _voice = "";

        public string Name { get; } = name;

        public string Voice
        {
            get
            {
                if (!File.Exists(voicePath)) return "";

                var writeTime = File.GetLastWriteTimeUtc(voicePath);
                lock (_lock)
                {
                    if (writeTime != _loadedWriteTime)
                    {
                        _voice = MarkdownChunker.StripComments(File.ReadAllText(voicePath)).Trim();
                        _loadedWriteTime = writeTime;
                    }
                    return _voice;
                }
            }
        }
    }
}
