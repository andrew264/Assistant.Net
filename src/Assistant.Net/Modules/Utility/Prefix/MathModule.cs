using Assistant.Net.Options;
using Assistant.Net.Utilities;
using Discord.Commands;
using Microsoft.Extensions.Options;

namespace Assistant.Net.Modules.Utility.Prefix;

public class MathModule(IOptions<DiscordOptions> options) : ModuleBase<SocketCommandContext>
{
    [Command("calc", RunMode = RunMode.Async)]
    [Alias("math", "calculate", "eval")]
    public async Task CalculateAsync([Remainder] string? expression = null)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            await ReplyAsync($"Please provide a mathematical expression. Try `{options.Value.Prefix}calc 2 + 2 * 4`.");
            return;
        }

        if (expression.Length > 256)
        {
            await ReplyAsync("Expression is too long.");
            return;
        }

        try
        {
            var result = await Task.Run(() => MathUtils.Evaluate(expression));

            var formattedResult = result % 1 == 0
                ? result.ToString("F0")
                : result.ToString("G20");
            await ReplyAsync($"```\n{formattedResult}\n```");
        }
        catch (DivideByZeroException)
        {
            await ReplyAsync("Error: Cannot divide by zero.");
        }
        catch (ArgumentException ex)
        {
            await ReplyAsync($"Syntax Error: {ex.Message}");
        }
        catch (InvalidOperationException ex)
        {
            await ReplyAsync($"Evaluation Error: {ex.Message}");
        }
        catch (Exception)
        {
            await ReplyAsync("An unexpected error occurred while evaluating the expression.");
        }
    }
}