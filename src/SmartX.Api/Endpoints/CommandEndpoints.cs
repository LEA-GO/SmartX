using System.Security.Claims;
using SmartX.Api.Services;
using SmartX.Core.Commands;
using SmartX.Core.Contracts;

namespace SmartX.Api.Endpoints;

// Manual overrides sent to the mesh, and taking them back.
public static class CommandEndpoints
{
    public static IEndpointRouteBuilder MapCommandEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/commands").WithTags("Commands");

        group.MapPost("/", (
            IssueCommandRequest request,
            ClaimsPrincipal user,
            CommandDispatcher dispatcher) =>
        {
            CommandResultDto result = dispatcher.Issue(request, Operator(user), DateTimeOffset.UtcNow);

            return Respond(result);
        })
            .WithName("IssueCommand")
            .WithSummary("Sends a manual override to one device or a whole zone.");

        group.MapPost("/suggested", (
            IssueCommandRequest request,
            ClaimsPrincipal user,
            CommandDispatcher dispatcher,
            SuggestionService suggestions) =>
        {
            CommandResultDto result = dispatcher.Issue(
                request, Operator(user), DateTimeOffset.UtcNow, CommandOrigin.Suggestion);

            if (result.Accepted)
            {
                // Acting on advice is itself worth counting, so the panel can report how
                // often its suggestions were taken.
                suggestions.MarkApplied();
            }

            return Respond(result);
        })
            .WithName("ApplySuggestedCommand")
            .WithSummary("Runs a command the suggestion engine proposed.");

        group.MapPost("/undo", (ClaimsPrincipal user, CommandDispatcher dispatcher) =>
        {
            CommandResultDto result = dispatcher.Undo(Operator(user), DateTimeOffset.UtcNow);

            return Respond(result);
        })
            .WithName("UndoCommand")
            .WithSummary("Puts the most recent override back the way it was.");

        group.MapPost("/redo", (ClaimsPrincipal user, CommandDispatcher dispatcher) =>
        {
            CommandResultDto result = dispatcher.Redo(Operator(user), DateTimeOffset.UtcNow);

            return Respond(result);
        })
            .WithName("RedoCommand")
            .WithSummary("Reapplies the command that was last undone.");

        group.MapGet("/", (CommandDispatcher dispatcher, int? take) =>
                Results.Ok(dispatcher.RecentCommands(Math.Clamp(take ?? 25, 1, CommandDispatcher.LogCapacity))))
            .WithName("CommandUndoStack")
            .WithSummary("The command log, newest first.");

        group.MapGet("/stack", (CommandDispatcher dispatcher) => Results.Ok(dispatcher.Stack()))
            .WithName("CommandStack")
            .WithSummary("What undo and redo would do next.");

        return app;
    }

    // A refused command answers in the shape the dashboard already knows how to read, so the
    // reason reaches the operator instead of a bare 400.
    private static IResult Respond(CommandResultDto result) =>
        result.Accepted
            ? Results.Ok(result)
            : Results.BadRequest(new ApiError(result.Error ?? result.Summary, []));

    // Who is issuing the command. Every command endpoint needs an operator session, so the
    // claims are always there; the fallback only covers a principal with no email claim.
    private static string Operator(ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.Email)
        ?? user.Identity?.Name
        ?? "operator";
}
