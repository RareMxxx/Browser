using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using L1Browser;

internal static partial class Program
{
    private sealed class MarkdownMock : HttpMessageHandler
    {
        internal readonly TaskCompletionSource CloseBold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StreamContent(new Steps(CloseBold.Task, Finish.Task)) });
        }

        private sealed class Steps(Task closeBold, Task finish) : MemoryStream
        {
            private int _step;
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
            {
                static string Delta(string text) => "data: " + JsonSerializer.Serialize(
                    new { type = "response.output_text.delta", delta = text }) + "\n\n";
                int step = _step++;
                if (step == 1) await closeBold.WaitAsync(token);
                if (step == 2) await finish.WaitAsync(token);
                string frame = step switch
                {
                    0 => Delta("## Итог\n**заголовко"),
                    1 => Delta("*") + Delta("*"),
                    2 => "data: {\"type\":\"response.completed\"}\n\n",
                    _ => ""
                };
                return Encoding.UTF8.GetBytes(frame, buffer.Span);
            }
        }
    }

    private static bool HasLiveText(AnalysisPanel panel, string text) =>
        panel.LiveAnswer.Children.OfType<TextBlock>().Any(x => x.Text.Contains(text));

    private static bool HasBold(StackPanel panel) => panel.Children.Count == 2 &&
        panel.Children[0] is TextBlock { Text: "Итог", FontSize: 18 }
        && panel.Children[1] is TextBlock { Inlines.FirstInline: Run { Text: "заголовко" } bold }
        && bold.FontWeight == FontWeights.Bold;

    private static async Task StreamMarkdown(Grid host)
    {
        var mock = new MarkdownMock();
        using var client = new HttpClient(mock);
        string? copied = null;
        var ui = new AnalysisPanel { Client = client, WriteClipboard = text => copied = text };
        Grid.SetColumn(ui, 1);
        host.Children.Add(ui);
        ui.Open();
        host.UpdateLayout();
        Click(ui.Config);
        ui.Model.Text = "offline-mock";
        ui.Secret.Password = Key;
        ui.Remember.IsChecked = false;
        Click(ui.Apply);
        ui.Prompt.Text = "Покажи заголовок и выдели слово жирным";
        Click(ui.Send);
        await Wait(() => HasLiveText(ui, "**заголовко"), "Partial bold");
        var heading = ui.LiveAnswer.Children[0];
        var focus = System.Windows.Input.Keyboard.FocusedElement;
        ui.Prompt.Text = "Черновик";
        ui.Prompt.CaretIndex = 3;
        Preview(ui, "markdown-open");
        mock.CloseBold.SetResult();
        await Wait(() => HasBold(ui.LiveAnswer), "Closed bold");
        Check(ui.Busy && ui.LiveAnswer.Children[0] == heading && ui.Prompt.CaretIndex == 3 &&
            System.Windows.Input.Keyboard.FocusedElement == focus, "Stable heading, focus and caret");
        Preview(ui, "markdown-live");
        var current = Chats(ui)[0];
        Click(ui.NewChat);
        Call(ui, "SelectChat", current);
        Check(HasBold(ui.LiveAnswer), "Rebuild active response");
        host.ColumnDefinitions[1].Width = new GridLength(310);
        Preview(ui, "markdown-narrow");
        host.ColumnDefinitions[1].Width = new GridLength(382);
        mock.Finish.SetResult();
        await Wait(() => !ui.Busy, "Markdown done");
        Preview(ui, "markdown-done");
        var done = ui.Transcript.Children.OfType<StackPanel>().Single();
        Check(HasBold(done) && mock.Count == 1 && ui.Prompt.Text == "Черновик", "Final Markdown");
        Click(ui.Transcript.Children.OfType<DockPanel>().First().Children.OfType<Button>().Single());
        Check(copied == "## Итог\n**заголовко**", "Copy source retains Markdown");
        ui.Reset();
        host.Children.Remove(ui);
    }
}
