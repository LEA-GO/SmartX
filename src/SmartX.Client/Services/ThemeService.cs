using Microsoft.JSInterop;

namespace SmartX.Client.Services;

// Reads and writes the light or dark preference. The theme itself is applied by a script in
// index.html before the first paint; this only handles later changes.
public sealed class ThemeService
{
    private readonly IJSRuntime _js;

    public ThemeService(IJSRuntime js) => _js = js;

    public string Current { get; private set; } = "light";

    public bool IsDark => Current == "dark";

    public async Task InitialiseAsync()
    {
        try
        {
            Current = await _js.InvokeAsync<string>("smartx.getTheme").ConfigureAwait(false);
        }
        catch (JSException)
        {
            Current = "light";
        }
    }

    public async Task ToggleAsync()
    {
        Current = IsDark ? "light" : "dark";

        try
        {
            await _js.InvokeVoidAsync("smartx.setTheme", Current).ConfigureAwait(false);
        }
        catch (JSException)
        {
            // Storage can be blocked in private browsing; the switch still applies for
            // this session.
        }
    }
}
