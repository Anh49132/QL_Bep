using System.Text.Json;
using Microsoft.Playwright;
using Npgsql;
using static Microsoft.Playwright.Assertions;

// Run from the repository root while scripts/Test-Week5.ps1 -Preview is running.
var root = Directory.GetCurrentDirectory();
var artifacts = Path.Combine(root, ".artifacts", "week5");
using var preview = JsonDocument.Parse(File.ReadAllText(Path.Combine(artifacts, "preview.json")));
var testDatabase = preview.RootElement.GetProperty("database").GetString()!;
if (!testDatabase.StartsWith("bepnha_week5_", StringComparison.Ordinal)) throw new InvalidOperationException("Use the disposable week5 preview only.");
var webUrl = preview.RootElement.GetProperty("webUrl").GetString()!;
var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("ConnectionStrings__RestaurantDb")) { Database = testDatabase };
await using var database = NpgsqlDataSource.Create(connection.ConnectionString);
async Task Sql(string sql) { await using var command = database.CreateCommand(sql); await command.ExecuteNonQueryAsync(); }
async Task<long> OrderCount(string session) {
    await using var command = database.CreateCommand("SELECT count(*) FROM \"Orders\" WHERE \"TableSessionId\" = $1");
    command.Parameters.AddWithValue(Guid.Parse(session));
    return (long)(await command.ExecuteScalarAsync())!;
}
void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
SetDefaultExpectTimeout(20000);
using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "msedge", Headless = true });
await using var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 1440, Height = 1000 } });
var page1 = await context.NewPageAsync();
var page2 = await context.NewPageAsync();
var pageErrors = new List<string>();
page1.PageError += (_, error) => pageErrors.Add(error);
page2.PageError += (_, error) => pageErrors.Add(error);
await page1.GotoAsync($"{webUrl}/?table=1");
await page2.GotoAsync($"{webUrl}/?table=2");
await Expect(page1.Locator(".menu-card")).ToHaveCountAsync(10);
await Expect(page2.Locator(".menu-card")).ToHaveCountAsync(10);
async Task<string> Session(IPage page, int table) => await page.EvaluateAsync<string>("table => JSON.parse(localStorage.getItem('bepnha:v1:table:' + table)).sessionId", table);
var session1 = await Session(page1, 1);
var session2 = await Session(page2, 2);
Check(session1 != session2, "Tables share a session.");
await page1.Locator("#search").FillAsync("phở");
await Expect(page1.Locator(".menu-card")).ToHaveCountAsync(1);
await page1.Locator("#search").FillAsync("");
await page1.GetByRole(AriaRole.Button, new() { Name = "Đồ uống", Exact = true }).ClickAsync();
await Expect(page1.Locator(".menu-card")).ToHaveCountAsync(2);
await page1.GetByRole(AriaRole.Button, new() { Name = "Tất cả", Exact = true }).ClickAsync();
await page1.Locator("[data-menu-id='1']").ClickAsync();
await page1.Locator("[data-menu-id='1']").ClickAsync();
await page1.Locator("[data-menu-id='9']").ClickAsync();
await Expect(page1.Locator("#cart-count")).ToHaveTextAsync("3 món");
await Expect(page1.Locator("#cart-total")).ToContainTextAsync("115.000");
await page1.GetByRole(AriaRole.Button, new() { Name = "Giảm Cơm gà", Exact = true }).ClickAsync();
await page1.GetByRole(AriaRole.Button, new() { Name = "Tăng Cơm gà", Exact = true }).ClickAsync();
await page1.Locator("#order-notes").FillAsync("Ít đá cho trà đào.");
await page1.GetByRole(AriaRole.Textbox, new() { Name = "Ghi chú Cơm gà", Exact = true }).FillAsync("Không hành");
await page2.Locator("[data-menu-id='2']").ClickAsync();
await Expect(page2.Locator("#cart-total")).ToContainTextAsync("50.000");
await Expect(page1.Locator("#cart-count")).ToHaveTextAsync("3 món");
await page1.ReloadAsync();
await Expect(page1.Locator("#cart-total")).ToContainTextAsync("115.000");
Check(await Session(page1, 1) == session1, "Session did not survive reload.");
await Expect(page1.Locator("#order-notes")).ToHaveValueAsync("Ít đá cho trà đào.");
await page1.ScreenshotAsync(new() { Path = Path.Combine(artifacts, "desktop.png") });
Console.WriteLine("PASS A: two tables, menu search/categories, cart controls/notes, local persistence, desktop screenshot.");

// Change the actual DB after the browser has loaded prices: final amount must come from server.
await Sql("UPDATE \"MenuItems\" SET \"Price\" = 46000 WHERE \"Id\" = 1");
var seenPost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var releasePost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var postCount = 0;
await page1.RouteAsync("**/orders", async route => {
    if (route.Request.Method == "POST") { Interlocked.Increment(ref postCount); seenPost.TrySetResult(); await releasePost.Task; }
    await route.ContinueAsync();
});
await page1.Locator("#submit-order").ClickAsync();
await seenPost.Task.WaitAsync(TimeSpan.FromSeconds(10));
await Expect(page1.Locator("#submit-order")).ToBeDisabledAsync();
await page1.Locator("#submit-order").DispatchEventAsync("click");
Check(postCount == 1, "Duplicate send request while in flight.");
releasePost.TrySetResult();
await Expect(page1.Locator("#notice")).ToContainTextAsync("117.000");
await Expect(page1.Locator("#cart-count")).ToHaveTextAsync("0 món");
await Expect(page1.Locator("#recent-order .order-card")).ToHaveCountAsync(1);
await Expect(page1.Locator("#recent-order .order-footer strong")).ToContainTextAsync("117.000");
Check(await OrderCount(session1) == 1, "Double submission created two orders.");
await page1.UnrouteAsync("**/orders");
await Sql("UPDATE \"MenuItems\" SET \"Price\" = 45000 WHERE \"Id\" = 1");
await page2.Locator("#submit-order").ClickAsync();
await Expect(page2.Locator("#notice")).ToContainTextAsync("50.000");
await page1.Locator("#orders-tab").ClickAsync();
await page2.Locator("#orders-tab").ClickAsync();
await Expect(page1.Locator("#orders-list .order-card")).ToHaveCountAsync(1);
await Expect(page2.Locator("#orders-list .order-card")).ToHaveCountAsync(1);
await Expect(page1.Locator("#orders-list .order-heading h3")).ToContainTextAsync("Bàn 01");
await Expect(page2.Locator("#orders-list .order-heading h3")).ToContainTextAsync("Bàn 02");
await page1.Locator("#new-session").ClickAsync();
await page1.Locator("#confirm-accept").ClickAsync();
await Expect(page1.Locator("#orders-list .empty")).ToBeVisibleAsync();
var newSession1 = await Session(page1, 1);
Check(newSession1 != session1 && await Session(page2, 2) == session2, "New session affected another table.");
Console.WriteLine("PASS B: send lock, server price 117000 overrides estimate 115000, correct table orders and new session isolation.");

// Real POST reaches API/DB, then the browser loses the response.
await page1.Locator("#menu-tab").ClickAsync();
await page1.Locator("[data-menu-id='9']").ClickAsync();
await page1.RouteAsync("**/orders", async route => {
    if (route.Request.Method == "POST") { await route.FetchAsync(); await route.AbortAsync(); }
    else await route.ContinueAsync();
});
await page1.Locator("#submit-order").ClickAsync();
await Expect(page1.Locator("#uncertain")).ToBeVisibleAsync();
await Expect(page1.Locator("#submit-order")).ToBeDisabledAsync();
Check(await OrderCount(newSession1) == 1, "Lost-response request did not reach real DB.");
await page1.UnrouteAsync("**/orders");
await page1.ReloadAsync();
await Expect(page1.Locator("#uncertain")).ToBeVisibleAsync();
await Expect(page1.Locator("#cart-count")).ToHaveTextAsync("1 món");
await page1.Locator("#check-uncertain").ClickAsync();
await Expect(page1.Locator("#orders-list .order-card")).ToHaveCountAsync(1);
await Expect(page1.Locator("#resolve-found")).ToBeEnabledAsync();
await page1.Locator("#resolve-found").ClickAsync();
await page1.Locator("#confirm-accept").ClickAsync();
await Expect(page1.Locator("#uncertain")).ToBeHiddenAsync();
await Expect(page1.Locator("#cart-count")).ToHaveTextAsync("0 món");
Check(await OrderCount(newSession1) == 1, "Reconciliation sent another order.");
Console.WriteLine("PASS: lost response after real DB commit persists across reload, blocks resend, reconciles without duplicate.");

await page1.Locator("#menu-tab").ClickAsync();
await page1.Locator("[data-menu-id='9']").ClickAsync();
await Sql("UPDATE \"MenuItems\" SET \"IsAvailable\" = false WHERE \"Id\" = 9");
await page1.Locator("#submit-order").ClickAsync();
await Expect(page1.Locator("#notice")).ToContainTextAsync("ngừng bán");
await Expect(page1.Locator("#cart-count")).ToHaveTextAsync("1 món");
await Expect(page1.Locator("#uncertain")).ToBeHiddenAsync();
await Sql("UPDATE \"MenuItems\" SET \"IsAvailable\" = true WHERE \"Id\" = 9");
await page1.GetByRole(AriaRole.Button, new() { Name = "Xóa Trà đào", Exact = true }).ClickAsync();

await File.WriteAllTextAsync(Path.Combine(artifacts, "run-worker"), "run");
await page1.Locator("#orders-tab").ClickAsync();
await Expect(page1.Locator("#orders-list .status")).ToHaveTextAsync("Đang chuẩn bị", new() { Timeout = 30000 });
Console.WriteLine("PASS: validation retains cart; real Worker status arrives through polling.");

await page2.SetViewportSizeAsync(390, 844);
await page2.Locator("#menu-tab").ClickAsync();
await page2.Locator("[data-menu-id='1']").ClickAsync();
await Expect(page2.Locator("#mobile-cart")).ToBeVisibleAsync();
await page2.Locator("#mobile-cart").ClickAsync();
await Expect(page2.Locator("#cart")).ToHaveAttributeAsync("aria-modal", "true");
Check(await page2.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"), "Mobile horizontal overflow.");
await page2.ScreenshotAsync(new() { Path = Path.Combine(artifacts, "mobile-cart.png") });
await page2.Locator("#close-cart").ClickAsync();
await page2.ScreenshotAsync(new() { Path = Path.Combine(artifacts, "mobile.png") });
await page1.SetViewportSizeAsync(1024, 768);
await page1.Locator("#menu-tab").ClickAsync();
await Expect(page1.Locator("#cart")).ToBeVisibleAsync();
Check(await page1.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"), "Tablet horizontal overflow.");
await page1.ScreenshotAsync(new() { Path = Path.Combine(artifacts, "tablet.png") });
await page1.Locator("#show-credits").ClickAsync();
await Expect(page1.Locator("#credits-list article")).ToHaveCountAsync(10);
await page1.Locator("#close-credits").ClickAsync();
Console.WriteLine("PASS: mobile cart drawer, tablet/desktop layout, no horizontal overflow and 10 image credits.");

var gets = 0;
page1.Request += (_, req) => { if (req.Method == "GET" && req.Url.Contains("/orders?")) Interlocked.Increment(ref gets); };
await page1.EvaluateAsync("window.dispatchEvent(new PageTransitionEvent('pagehide'))");
await Task.Delay(300);
var afterLeave = gets;
await Task.Delay(11000);
Check(gets == afterLeave, "Polling continued after pagehide.");
await page1.RunAndWaitForResponseAsync(
    () => page1.EvaluateAsync("window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true }))"),
    r => r.Url.Contains("/orders?"), new() { Timeout = 15000 });
Check(pageErrors.Count == 0, string.Join(Environment.NewLine, pageErrors));
Console.WriteLine("PASS: polling timer released on pagehide, resumes on pageshow; no unhandled JavaScript errors.");
