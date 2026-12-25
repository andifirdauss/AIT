using System.Text;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Memory;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using AIThread.Service.Skills;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Business;

public sealed partial class BusinessMemoryWriter
{
    private async Task<WriterAnswer> AskWriterAsync(
        string model, string projectName, BusinessPage? page, PageTarget target, IReadOnlyList<ThreadDigest> threads,
        IReadOnlyList<ImageAttachment> images, CancellationToken cancellationToken)
    {
        string Input(bool withImages)
        {
            var input = new StringBuilder();
            input.Append("# Project\n").Append(projectName).Append("\n\n");
            input.Append("# Language\n").Append(TextLanguage.Ui).Append("\n\n");
            input.Append("# Page\n").Append($"{page?.Module ?? target.Module} — {page?.Title ?? target.Title}\n\n");
            input.Append("# Current page\n").Append(page is null ? "(new page)" : page.Content).Append("\n\n");
            input.Append("# New information from the developer threads\n");
            foreach (var thread in threads) input.Append(thread.Text).Append('\n');
            if (images.Count > 0)
            {
                input.Append(withImages
                    ? $"\n# Screenshots\n{images.Count} image(s) from these threads are attached, numbered Image 1 to Image {images.Count} in order.\n"
                    : "\n# Screenshots\nThe threads had screenshots, but they cannot be shown to you. Do not reference new images.\n");
            }
            return input.ToString();
        }

        ChatCompletionResult reply;
        try
        {
            reply = await AskAsync(Input(images.Count > 0), images);
        }
        catch (NineRouterException ex) when (images.Count > 0 && ex.StatusCode is 400 or 413 or 415 or 422)
        {
            // The model or route does not take images: write from the text alone.
            logger.LogInformation(ex, "Business writer model refused images; retrying without them.");
            reply = await AskAsync(Input(false), null);
        }

        var json = SkillAi.ParseObject(reply.Content);
        var content = SkillAi.Text(json?["content"]);
        if (content is null || content.Length < 20)
            throw new OrchestrationException(reply.FinishReason == "length"
                ? Lang.T("jawaban model terpotong (halaman terlalu panjang untuk batas token)", "the model answer was cut off (the page is too long for the token limit)")
                : Lang.T("model tidak menjawab JSON berisi halaman", "the model did not answer with JSON holding a page"));
        var summary = SkillAi.Text(json?["summary"]);
        if (threads.Any(t => t.Evidence is { NeedsConfirmation: true }))
        {
            // Keep the warning with the revision and its summary even if the writer ignored the evidence.
            var language = TextLanguage.Guess([page?.Content]) ?? TextLanguage.Guess([content]) ?? TextLanguage.Ui;
            using var scope = Lang.Use(language);
            var qualifications = threads.Where(t => t.Evidence is { NeedsConfirmation: true })
                .Select(t => t.Evidence!.Qualification()).Distinct();
            var warning = Lang.T("Perlu konfirmasi: ", "Needs confirmation: ") + string.Join(" ", qualifications);
            content = $"> **{warning}**\n\n{content}";
            summary = warning + (summary is null ? "" : " " + summary);
        }
        if (content.Length > BusinessPageStore.MaxContentChars) throw new OrchestrationException(Lang.T("halaman hasil model terlalu panjang", "the page from the model is too long"));

        return new WriterAnswer(content, summary, SkillAi.Text(json?["labels"]), SkillAi.Text(json?["changeNote"]));

        Task<ChatCompletionResult> AskAsync(string input, IReadOnlyList<ImageAttachment>? attached) => router.ChatAsync(new ChatCompletionRequest
        {
            Model = model,
            Messages = [ChatMessages.System(AgentPrompts.BusinessWriter), ChatMessages.User(input, attached)],
            Temperature = 0.2,
            MaxTokens = WriterMaxTokens
        }, cancellationToken: cancellationToken);
    }
}
