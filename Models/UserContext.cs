namespace Phuoc_AI.Models
{
    public class UserContext
    {
        public string Intent { get; set; } = "";
        public string Topic { get; set; } = "";
        public string Emotion { get; set; } = "";
        public string QuestionType { get; set; } = "";
        public List<string> KeyConcepts { get; set; } = [];

        /// <summary>The question rewritten to stand on its own, used for vector search.</summary>
        public string SearchQuery { get; set; } = "";
    }
}
