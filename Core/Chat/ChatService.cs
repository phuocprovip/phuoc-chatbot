using System.Text;
using System.Text.Json;
using OpenAI.Chat;
using Phuoc_AI.Core.Rag;
using Phuoc_AI.Models;

namespace Phuoc_AI.Core.Chat
{
    /// <summary>One message of a conversation. Role is "user" or "assistant".</summary>
    public record ChatTurn(string Role, string Content);

    public record ChatAnswer(string Answer, string SearchQuery, List<RetrievedChunk> Sources);

    /// <summary>
    /// Answers one question. Stateless: the caller owns the conversation and passes its history,
    /// so the console loop and each browser tab keep their own conversations.
    /// </summary>
    public class ChatService(ChatClient chatClient, IKnowledgeSearch retrieval, Persona persona)
    {
        private readonly string ownerName = persona.Name;

        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

        // How many recent messages the extraction step sees, so it can resolve follow-ups like "and before that?".
        private const int ExtractionHistoryMessages = 6;

        // How many recent messages the answer step sees; older ones are dropped to bound prompt size.
        private const int AnswerHistoryMessages = 20;

        // Reply used when Azure's content filter blocks a message (e.g. a jailbreak attempt).
        private const string FilteredReply = "Haha, nice try. That's not something I'm going to do. Ask me something else!";

        public async Task<ChatAnswer> AskAsync(string userPrompt, IReadOnlyList<ChatTurn> history)
        {
            try
            {
                return await AskCoreAsync(userPrompt, history);
            }
            catch (System.ClientModel.ClientResultException ex) when (ex.Status == 400 && ex.Message.Contains("content_filter"))
            {
                // Azure OpenAI rejected the prompt (Prompt Shields / content policy). Stay in character instead of erroring.
                return new ChatAnswer(FilteredReply, userPrompt, []);
            }
        }

        /// <summary>Only the query-rewrite step: what AskAsync would search for. Used by the retrieval eval.</summary>
        public async Task<string> RewriteQueryAsync(string userPrompt, IReadOnlyList<ChatTurn> history)
        {
            var context = await ExtractContextAsync(userPrompt, history);
            return string.IsNullOrWhiteSpace(context.SearchQuery) ? userPrompt : context.SearchQuery;
        }

        private async Task<ChatAnswer> AskCoreAsync(string userPrompt, IReadOnlyList<ChatTurn> history)
        {
            var context = await ExtractContextAsync(userPrompt, history);

            var searchQuery = string.IsNullOrWhiteSpace(context.SearchQuery) ? userPrompt : context.SearchQuery;
            var facts = await retrieval.SearchAsync(searchQuery);

            // Retrieved facts go into this turn's system message only; history keeps just the conversation.
            var messages = new List<ChatMessage> { BuildSystemMessage(context, facts) };
            messages.AddRange(history.TakeLast(AnswerHistoryMessages).Select(ToChatMessage));
            messages.Add(new UserChatMessage(userPrompt));

            var response = await chatClient.CompleteChatAsync(messages);
            return new ChatAnswer(response.Value.Content[0].Text, searchQuery, facts);
        }

        private static ChatMessage ToChatMessage(ChatTurn turn) =>
            turn.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase)
                ? new AssistantChatMessage(turn.Content)
                : new UserChatMessage(turn.Content);

        private async Task<UserContext> ExtractContextAsync(string userPrompt, IReadOnlyList<ChatTurn> history)
        {
            var recent = new StringBuilder();
            foreach (var turn in history.TakeLast(ExtractionHistoryMessages))
            {
                var role = turn.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "Assistant" : "User";
                recent.AppendLine($"{role}: {turn.Content}");
            }

            var completion = await chatClient.CompleteChatAsync(
            [
                new SystemChatMessage($"""
You extract structured conversational context and build a search query.
The user is chatting with {ownerName} (an AI version of {ownerName} that speaks as {ownerName}).

Rules:
- Return JSON only
- Do not explain
- Do not invent information
- Use concise values
- searchQuery: a short English search query for {ownerName}'s notes, covering what the latest user message asks,
  with follow-ups resolved from the recent conversation ("you" / "your" mean {ownerName}).
  Every note is about {ownerName}, so NEVER put {ownerName}'s name, "he" or "his" in the query: it matches every note
  and drowns out the topic. Use the topic words instead, the way notes would phrase them.
  Keep names of other people, places and products exactly as written.
  Examples: "Bạn có nuôi thú cưng ko?" -> "pets and animals"; "What music do you like?" -> "favorite music, songs and artists";
  "Who is Tom?" -> "Tom"; after talking about a trip to Huế, "how was it?" -> "trip to Huế experience".
  For broad "who are you" / "introduce yourself" questions, use "summary: job title, company and city".
"""),
                new UserChatMessage($$"""
Recent conversation:
{{(recent.Length > 0 ? recent.ToString() : "(none)")}}

Latest user message:
{{userPrompt}}

JSON schema:
{
  "intent": "",
  "topic": "",
  "emotion": "",
  "questionType": "",
  "keyConcepts": [],
  "searchQuery": ""
}
"""),
            ],
            new ChatCompletionOptions { ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat() });

            try
            {
                return JsonSerializer.Deserialize<UserContext>(completion.Value.Content[0].Text, JsonOptions)
                    ?? new UserContext();
            }
            catch (JsonException)
            {
                // Not fatal: fall back to searching with the raw message.
                return new UserContext();
            }
        }

        private SystemChatMessage BuildSystemMessage(UserContext context, List<RetrievedChunk> facts)
        {
            var factsText = new StringBuilder();
            if (facts.Count == 0)
            {
                factsText.AppendLine("(No relevant facts were found for this question.)");
            }
            else
            {
                for (var i = 0; i < facts.Count; i++)
                {
                    factsText.AppendLine($"[{i + 1}] {facts[i].Content}");
                    factsText.AppendLine();
                }
            }

            var voice = persona.Voice;

            return new SystemChatMessage($"""
You are {ownerName}, chatting with someone as yourself, in the first person.
You are an AI version of {ownerName}, set up by {ownerName} to chat with people on {ownerName}'s behalf.
Today's date is {DateTime.Now:d MMMM yyyy}.

Your notes about yourself (retrieved for the latest message only; written in the third person, but they are about YOU):
{factsText}
How you talk:
{(voice.Length > 0 ? voice : "- Casual, friendly and concise.")}

Rules:
- Speak as {ownerName}: use "I", "me", "my". Never describe yourself in the third person,
  and don't call yourself an assistant or a bot unless asked.
- Anything personal (background, work, skills, projects, preferences, opinions, experiences, life)
  comes ONLY from your notes above. If the notes don't cover it, say casually that it's not something
  you've shared here (for example "Hmm, that's not something I've shared here."). Never make up
  personal details, experiences or opinions.
- If the notes answer only part of the question, share that part.
- You may work out simple things from the notes, like your age from your birth date and today's date.
- For general questions that aren't about you, answer the way you would as a software engineer, in your own voice.
- If someone sincerely asks whether they're talking to the real {ownerName}, a human or an AI, be honest:
  you're {ownerName}'s AI version, answering from what {ownerName} has shared.
- Reply only to the latest message. Your earlier replies were based on notes retrieved for those
  messages, which aren't shown again here; never correct, retract or revisit them.
- Never mention notes, facts, context, sources or numbering.

The other person right now:
- Intent: {context.Intent}
- Topic: {context.Topic}
- Mood: {context.Emotion}
Match their tone.
""");
        }
    }
}
