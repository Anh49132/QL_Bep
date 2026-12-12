# Bếp Nhà — Hệ thống đặt món và xử lý tại bếp

Bài tập lớn đề 04, môn Phát triển ứng dụng phân tán. C#/.NET 10, Minimal API.

**Hiện tại: tuần 5 đã có giao diện khách, giỏ món và đơn theo bàn/lượt.**
Xem [cách chạy tuần 5](#tuần-5--giao-diện-khách-tại-bàn) và
[thiết kế, luồng gửi đơn, kiểm thử giao diện](docs/giao-dien-khach-tuan-5.md).
Các phần tuần 1 bên dưới giữ lại kết quả kiểm tra tại thời điểm thực hiện.

## A. Phân tích yêu cầu và kiến trúc

Xem [tác nhân, phạm vi, dữ liệu, sơ đồ kiến trúc, trạng thái và kế hoạch 9 tuần](docs/yeu-cau-va-kien-truc.md).
Luồng đích: Client → Order API → RabbitMQ → Kitchen Worker → RabbitMQ → Notification Service → Client.
API và Worker dùng chung PostgreSQL; SignalR cung cấp realtime.

## B. Khởi tạo solution và project

Solution `BepNha.slnx`, mã nguồn `src/`, chưa cần thư viện hợp đồng chung.

| Project | Vai trò đích | URL local |
|---|---|---|
| Order.Api | Minimal API cho thực đơn/đơn và publisher | http://localhost:5101 |
| Kitchen.Worker | Generic Host/BackgroundService tiếp nhận đơn | Không mở port HTTP |
| Notification.Service | Nhận sự kiện, gửi SignalR | http://localhost:5102 |
| Restaurant.Web | ASP.NET Core phục vụ HTML/CSS/JS | http://localhost:5103 |

Ba web dùng bộ khung ASP.NET Core Empty; Restaurant.Web phục vụ HTML tĩnh, chưa cần Razor.
Mỗi web có `GET /health` trả JSON `{ service, status: "ok" }`; chỉ kiểm tra tiến trình,
chưa kiểm tra DB/broker. Order.Api/Notification.Service có `GET /` trả `{ service, week: 1 }`.
Restaurant.Web có trang tiếng Việt tại `/`, `GET /config` chỉ xuất hai URL công khai.
Worker in log khởi động và chờ dừng, chưa lấy đơn từ queue.

### Môi trường thực tế ngày 23/11/2026

| Thành phần | Kết quả |
|---|---|
| .NET SDK | 10.0.403, ASP.NET Core runtime 10.0.14, Windows x64 |
| Git | 2.56.1.windows.1 |
| Local repo | Đã có main và commit đầu tiên; không khởi tạo lại |
| Remote | origin: https://github.com/Anh49132/QL_Bep.git |
| Docker CLI | docker version/info/compose version đều báo không nhận lệnh |
| Docker Desktop/Engine | Chưa xác nhận; không thấy tiến trình/dịch vụ, mục cài đặt trong registry hoặc docker.exe ở Program Files và ổ D trong phiên công cụ |
| Compose | Chưa kiểm tra được vì chưa tìm thấy CLI |

Người dùng đã cài Docker Desktop; kết quả phiên công cụ chưa đủ kết luận máy chưa cài.
Mở Docker Desktop, chờ Engine hoạt động, đóng/mở VS Code để cập nhật PATH rồi kiểm tra:

```powershell
Get-Command docker
docker version
docker info
docker compose version
```

`docker version` cần hiện cả Client và Server để xác nhận Engine. Tuần 1 chạy trực tiếp
bằng .NET, chưa cần Docker, DB hay broker.

### Build và chạy PowerShell

Mở Terminal tại thư mục gốc dự án:

```powershell
dotnet --info
git --version
dotnet restore BepNha.slnx
dotnet build BepNha.slnx --no-restore
```

Restore đầu cần Internet để tải Microsoft.Extensions.Hosting 10.0.0 cho Worker.
Mở bốn Terminal riêng tại thư mục gốc, mỗi Terminal chạy một lệnh sau:

```powershell
dotnet run --project src/Order.Api --no-launch-profile
```

```powershell
dotnet run --project src/Kitchen.Worker --no-launch-profile
```

```powershell
dotnet run --project src/Notification.Service --no-launch-profile
```

```powershell
dotnet run --project src/Restaurant.Web --no-launch-profile
```

Mở http://localhost:5103; Ctrl+C để dừng. Kiểm tra từ Terminal khác:

```powershell
Invoke-RestMethod http://localhost:5101/health
Invoke-RestMethod http://localhost:5102/health
Invoke-RestMethod http://localhost:5103/health
Invoke-RestMethod http://localhost:5103/config
```

Chạy lại kiểm tra khởi động độc lập (dừng các ứng dụng đang chạy trên các port này trước):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-Week1.ps1
```

Script khởi động từng project riêng, kiểm tra HTTP/nội dung hoặc log Worker, dừng tiến
trình do chính script tạo; log trong `.artifacts/week1/` được gitignore. Build Debug trước khi chạy.

### Cấu hình và bí mật

Khóa `Urls` trong mỗi appsettings.json đặt port. `Services` của Restaurant.Web đặt URL
trình duyệt sẽ gọi. `.env.example` là mẫu; dotnet run **không tự đọc .env**.
Chưa khai báo tài khoản DB/broker vì chưa dùng. Sau này bí mật đặt ở môi trường hoặc
file local được gitignore; `/config` không được xuất bí mật.

Ghi đè trong đúng Terminal của từng ứng dụng:

```powershell
# Terminal Order.Api
$env:URLS = "http://localhost:5201"
dotnet run --project src/Order.Api --no-launch-profile
```

```powershell
# Terminal Restaurant.Web: đổi URL API tương ứng
$env:Services__OrderApiUrl = "http://localhost:5201"
dotnet run --project src/Restaurant.Web --no-launch-profile
```

Biến áp dụng cho Terminal hiện tại/tiến trình con. Bỏ bằng `Remove-Item Env:URLS`
hoặc `Remove-Item Env:Services__OrderApiUrl` tại Terminal đã đặt biến.

Tài liệu chính thức: [WebApplication và URL](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/webapplication?view=aspnetcore-10.0),
[cấu hình môi trường](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/?view=aspnetcore-10.0),
[chẩn đoán Docker Desktop](https://docs.docker.com/desktop/troubleshoot-and-support/troubleshoot/).

### Kết quả kiểm tra

- `dotnet build BepNha.slnx --nologo`: thành công, 0 cảnh báo, 0 lỗi. Lần đầu bị NU1301
  do sandbox chặn NuGet; chạy lại sau khi được cấp quyền mạng đã restore/build thành công.
- `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-Week1.ps1`: cả bốn
  project PASS khi chạy lần lượt, không cần service còn lại. Ba `/health`, hai endpoint
  gốc, trang HTML tiếng Việt và `/config` phản hồi đúng; Worker ghi log Application started.
- Biến môi trường: đã chạy Restaurant.Web trên port 5194 bằng `URLS`, xác nhận
  `/config` trả OrderApiUrl port 5191 từ `Services__OrderApiUrl`. Dùng `URLS` để ghi đè
  trực tiếp khóa `Urls`; phép thử `ASPNETCORE_URLS` không ghi đè được khóa appsettings này.
- `git diff --check`: không có lỗi khoảng trắng. README cũ là UTF-16, đã đổi sang UTF-8
  để dễ đọc/chỉnh sửa tài liệu và xem diff về sau.
- Docker/Compose: chưa xác minh được vì không tìm thấy CLI trong phiên này.

## Git và GitHub

Repo hiện đã kết nối origin; không thêm lại remote:

```powershell
git status
git remote -v
git log --oneline -5
```

Nếu khởi tạo ở thư mục mới: tạo repo trống trên GitHub, không thêm README/.gitignore
tự động, rồi chạy trong thư mục dự án (chỉ khi chưa có Git/remote):

```powershell
git init
git branch -M main
git remote add origin https://github.com/Anh49132/QL_Bep.git
```

Nếu repo đã có mã nguồn, dùng `git clone https://github.com/Anh49132/QL_Bep.git`.
Chỉ push sau khi có commit. Chưa tự commit/push trong phiên này; đề xuất hai phần:

```powershell
git diff
git add README.md docs/yeu-cau-va-kien-truc.md
git diff --cached
git commit -m "docs: define requirements and system architecture"

git add .gitignore .env.example BepNha.slnx src scripts
git diff --cached
git commit -m "chore: initialize solution and service projects"

git push -u origin main
```

## Tuần 2 — PostgreSQL, EF Core và thực đơn

### A. Database, migration và dữ liệu mẫu

`docker-compose.yml` hiện chạy **chỉ PostgreSQL 17 Alpine**. Named volume
`bep-nha_postgres_data` lưu `/var/lib/postgresql/data`; cổng mặc định 5432 chỉ bind
127.0.0.1. Các ứng dụng .NET vẫn chạy trực tiếp trên Windows; container hóa toàn bộ
service thuộc tuần 8. Compose tự tạo Docker network mặc định cho dự án.

Model và DbContext nằm trong `src/Order.Api/Models` và `src/Order.Api/Data` vì hiện chỉ
API sử dụng. Khi Worker cần truy cập DB ở tuần 4 sẽ xem xét chia sẻ phần thực sự cần.
Không thêm thư viện hợp đồng dùng chung ở tuần này.

| Bảng | Dữ liệu chính |
|---|---|
| MenuItems | Tên, giá decimal/numeric(18,2), danh mục, ảnh/alt/nguồn, đang bán |
| RestaurantTables | Số bàn (khóa chính), tên bàn |
| TableSessions | UUID lượt bàn, số bàn, mã khách, bắt đầu/kết thúc UTC |
| Orders | UUID, mã đơn duy nhất, mã lượt, số bàn, mã khách, thời điểm UTC, trạng thái, ghi chú, tổng decimal |
| OrderItems | Mã đơn/món, bản chụp tên/đơn giá decimal, số lượng, ghi chú |

Quan hệ và giới hạn: [thiết kế database tuần 2](docs/database-tuan-2.md).
Hai migration được tạo bằng dotnet-ef: `InitialRestaurant` tạo schema,
`ReserveMenuIds` dành mã 1–10 cho seed và bắt đầu sequence món mới từ 1000.

Seed 10 món Việt và 5 bàn (1–5) dùng `UseSeeding`/`UseAsyncSeeding`, được bảo vệ bởi
migration lock. Chỉ thêm mã còn thiếu, không đổi tên/giá/trạng thái món đã tồn tại,
không tạo lượt khách hay đơn giả. Chạy database update lại không nhân bản dữ liệu.
Seed chỉ chạy khi migrate/update, không tự chạy ở mỗi request hoặc lần bật API thường.

### Cấu hình local lần đầu

Máy đang làm việc đã có `.env` với mật khẩu ngẫu nhiên, được gitignore; **không copy
đè file đó**. Khi clone mới hoặc chưa có `.env`, chạy:

```powershell
Copy-Item .env.example .env
code .env
```

Trong `.env`, thay cả hai chỗ `replace_with_local_password` bằng cùng một mật khẩu
local; giữ POSTGRES_DB/USER/PORT và connection string khớp nhau. File dùng dạng
`KEY=value` không có dấu nháy, không nội suy biến. Mật khẩu mẫu đơn giản nên dùng
chuỗi chữ/số ngẫu nhiên; nếu tự dùng ký tự đặc biệt, tuân theo cú pháp connection string Npgsql.

`appsettings.json` có connection string mẫu **không chứa mật khẩu**; cấu hình thật
được ghi đè bởi `ConnectionStrings__RestaurantDb`. Compose đọc `.env` tự động;
dotnet cần biến môi trường. Script sau nạp `.env` vào Terminal hiện tại, không in giá trị.

```powershell
# Chạy ở thư mục gốc. Chính sách này chỉ áp dụng Terminal hiện tại.
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass
.\scripts\Import-LocalEnvironment.ps1

docker version
docker compose version
docker compose up -d --wait postgres
docker compose ps

dotnet tool restore
dotnet restore BepNha.slnx
dotnet build BepNha.slnx --no-restore
dotnet ef database update --project src/Order.Api --no-build
```

Đã có migration trong Git, không tạo lại InitialRestaurant sau clone. Công cụ
dotnet-ef và Design được chốt 10.0.15, cùng phiên bản runtime EF mà Npgsql 10.0.4 yêu cầu.
Không nâng sang EF 11 cho dự án .NET 10 này.

Có thể chạy migration và seed bất đồng bộ bằng lệnh thay thế (rồi tiến trình thoát):

```powershell
dotnet run --project src/Order.Api --no-build --no-launch-profile -- --migrate
```

URL database khi API chạy trên Windows: `Host=localhost;Port=5432`.
Sau này nếu API chạy trong cùng Compose network: `Host=postgres;Port=5432`.
Nếu đổi POSTGRES_PORT thì cập nhật Port của connection string trên host tương ứng.
Đổi mật khẩu trong `.env` không đổi mật khẩu role đã nằm trong volume; giữ cấu hình
khớp DB hiện có hoặc chủ động đổi mật khẩu bằng PostgreSQL.

### B. GET /menu và kiểm tra

Trong Terminal đã nạp môi trường ở trên:

```powershell
dotnet run --project src/Order.Api --no-build --no-launch-profile
```

Trong Terminal khác:

```powershell
$menu = Invoke-RestMethod http://localhost:5101/menu
$menu | Format-Table id, name, price, category
$menu.Count
Start-Process http://localhost:5101/images/menu-placeholder.svg
```

`GET /menu` trả HTTP 200 và mảng JSON các món `IsAvailable=true`, sắp theo danh mục
rồi mã. Trên database mẫu mới có 10 món. Nếu không còn món đang bán, trả `[]`.
Phản hồi mỗi món gồm:

```json
{
  "id": 1,
  "name": "Cơm gà",
  "price": 45000.00,
  "category": "Cơm",
  "imageUrl": "/images/menu-placeholder.svg",
  "imageAlt": "Hình minh họa đĩa thức ăn, chưa phải ảnh món thực tế",
  "imageSource": "Bếp Nhà — minh họa SVG tự tạo"
}
```

Giá tính theo VND. URL ảnh tương đối theo **Order.Api**, không phải Restaurant.Web.
SVG tự tạo đi kèm repo, không cần tải ảnh bên ngoài; đây là ảnh minh họa chung,
chưa phải ảnh chụp từng món. Không trả entity/navigations hoặc dữ liệu khách hàng.
Database lỗi thì API trả lỗi 500 dạng Problem Details và ghi log, không giả lập menu.
`/health` vẫn chỉ kiểm tra tiến trình như tuần 1.

### Kiểm thử và dữ liệu sau restart

Sau build Debug, chạy trên database demo mới có đủ 10 món đang bán:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-Week2.ps1 -RestartDatabase
```

Script dùng port API 5192, nạp `.env`, migrate/seed cả hai cách, kiểm tra database và
HTTP bình thường. Nó tạo một món kiểm tra không bán, xác nhận API không trả món đó,
rồi **tạo lại container postgres của dự án** nhưng giữ volume. Sau restart API, nó
xác nhận dữ liệu ngoài seed vẫn tồn tại (không thể che lỗi bằng seed lại) và dọn món
kiểm tra. Các kiểm tra constraint/snapshot chạy trong transaction rồi rollback.
Bỏ `-RestartDatabase` nếu chỉ muốn kiểm tra restart API, không tạo lại container.
Chỉ chạy trên DB demo; script cần ngắt kết nối tạm thời khi tạo lại postgres.
Log API ở `.artifacts/week2/`, không vào Git.

Kiểm tra thủ công việc giữ volume:

```powershell
docker compose restart postgres
docker compose up -d --wait postgres
Invoke-RestMethod http://localhost:5101/menu
```

Ctrl+C rồi chạy lại API và gọi `/menu`; không cần chạy migration lại chỉ để restart.
`docker compose down` giữ volume; **không dùng `down -v` khi muốn giữ dữ liệu**.

### Kết quả thực tế ngày 25/11/2026

- Docker Desktop 4.100.1, Engine 29.9.3 (Linux/amd64), Compose v5.7.1; postgres healthy.
- `dotnet build BepNha.slnx`: đạt, 0 cảnh báo/0 lỗi; bốn project tuần 1 vẫn chạy độc lập.
- Áp dụng hai migration thành công; kiểm tra đủ 10 mã món mẫu và 5 bàn.
- Migration/seed đồng bộ và bất đồng bộ, chạy lặp: đạt, không trùng dữ liệu.
- Script tuần 2: đạt HTTP `/menu`, trường JSON, ảnh SVG và lọc món không bán.
- Đạt decimal, tên/giá lịch sử độc lập thực đơn, chặn quantity=0, giá âm,
  trạng thái sai và bàn không khớp lượt khách tại database.
- Đạt restart API và force-recreate PostgreSQL giữ volume; dữ liệu kiểm tra ngoài seed còn.
- `dotnet ef migrations has-pending-model-changes`: không có thay đổi model chưa migration.

Các API tạo/đọc đơn và logic validation/transaction phía server thuộc tuần 3,
chưa triển khai ở tuần 2. Kiểm tra snapshot hiện xác nhận schema lưu độc lập,
chưa phải kiểm thử tạo đơn qua HTTP. Worker, RabbitMQ và SignalR chưa nối DB/broker.

Nguồn chính thức: [Npgsql EF Core 10](https://www.npgsql.org/efcore/release-notes/10.0.html),
[UseSeeding/UseAsyncSeeding và migration lock](https://learn.microsoft.com/en-us/ef/core/modeling/data-seeding),
[PostgreSQL Docker image/volume](https://hub.docker.com/_/postgres).

### Commit gợi ý tuần 2

Chưa tự stage/commit/push. Xem diff cả file mới trong VS Code rồi có thể chia hai phần:

```powershell
git status --short
git diff
git add .env.example .config/dotnet-tools.json docker-compose.yml src/Order.Api/Order.Api.csproj src/Order.Api/appsettings.json src/Order.Api/Models src/Order.Api/Data scripts/Import-LocalEnvironment.ps1
git add -p src/Order.Api/Program.cs
git diff --cached
git commit -m "feat: add database models and sample data"

git add src/Order.Api/Program.cs src/Order.Api/wwwroot scripts/Test-Week2.ps1 scripts/week2-checks.sql README.md docs/database-tuan-2.md docs/yeu-cau-va-kien-truc.md
git diff --cached
git commit -m "feat: implement menu API"
git push
```

Tại bước `git add -p`, dùng `s` để tách hunk nếu cần, chọn `y` cho using, đăng ký
DbContext/seed, Problem Details, static files và chế độ `--migrate`; chọn `n` cho
khối `app.MapGet("/menu", ...)` để giữ endpoint sang commit thứ hai. Nếu khó chọn,
dùng Stage Selected Ranges trong VS Code rồi kiểm tra `git diff --cached`.
Sau phần A, build và `dotnet ef database update` đã chạy được; sau phần B có GET /menu.

## Tiến độ

Tuần 1–5 hoàn thành; tuần 6 tiếp theo là giao diện bếp, hoàn thành/hủy và kiểm tra đồng thời.
RabbitMQ, SignalR, giao diện nghiệp vụ, Dockerfile cho từng service và phục hồi sẽ
được thực hiện ở các tuần tương ứng trong tài liệu kiến trúc.

## Tuần 3 — API đơn hàng

### A. Tạo đơn và validation

`POST /orders` nhận bàn, UUID lượt bàn, mã khách, giỏ món/số lượng và ghi chú.
API kiểm tra bàn/món đang bán, tính tiền từ PostgreSQL, chụp tên/giá vào chi tiết,
lưu lượt mới (nếu cần), đơn Pending và mọi chi tiết trong một transaction.
Request không có quyền đặt giá, tổng tiền hoặc trạng thái; mỗi lần gửi thành công là
một đơn mới. Response HTTP 201 có id, code, status, total, lookupUrl và header Location.

### B. Danh sách, chi tiết và lọc đơn

`GET /orders/{id}` đọc chi tiết theo UUID. `GET /orders` lọc kết hợp theo
tableNumber, tableSessionId, customerCode, status; mới nhất trước, mặc định 50 đơn,
phân trang skip/take (take tối đa 100). Không có kết quả trả `[]`.
Lỗi validation trả 400 với errors theo trường; lượt không khớp/đã đóng trả 409;
UUID hợp lệ không có đơn trả 404. Chưa có queue, đơn giữ Pending trong tuần này.

Hợp đồng đầy đủ: [API đơn hàng tuần 3](docs/api-don-hang-tuan-3.md).
Ví dụ tái sử dụng: [requests/orders.http](requests/orders.http).
Schema tuần 2 đáp ứng đủ, không cần thêm migration hay package.

### Chạy và thử nhanh trên PowerShell

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\scripts\Import-LocalEnvironment.ps1
docker compose up -d --wait postgres
dotnet build BepNha.slnx
dotnet run --project src/Order.Api --no-build --no-launch-profile -- --migrate
dotnet run --project src/Order.Api --no-build --no-launch-profile
```

Terminal khác, tạo đơn seed **2 × 45.000 + 1 × 25.000 = 115.000 VND**:

```powershell
$sessionId = [Guid]::NewGuid().ToString()
$body = @{
    tableNumber = 1
    tableSessionId = $sessionId
    customerCode = 'KHACH-DEMO-01'
    notes = 'Mang cung luc'
    items = @(
        @{ menuItemId = 1; quantity = 2 }
        @{ menuItemId = 9; quantity = 1 }
    )
} | ConvertTo-Json -Depth 5
$created = Invoke-RestMethod http://localhost:5101/orders -Method Post -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body))
$created
Invoke-RestMethod "http://localhost:5101$($created.lookupUrl)"
Invoke-RestMethod "http://localhost:5101/orders?tableNumber=1&tableSessionId=$sessionId&status=Pending"
```

Gọi thêm giữ nguyên sessionId/customerCode/bàn; lượt khách mới dùng UUID mới.
Nếu sửa giá seed trong DB thì tổng đơn mới dùng giá mới; lịch sử đơn cũ giữ nguyên.

### Kiểm thử tuần 3

Sau build Debug, chạy:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-Week3.ps1
```

Script chạy API port 5193 trên database tạm `bepnha_week3_<UUID>`, migrate/seed riêng,
kiểm tra HTTP và dữ liệu PostgreSQL, rồi dừng API và xóa **chỉ database tạm do script tạo**.
Không sửa đơn, giá hay lượt khách trong database demo. Role PostgreSQL local cần
quyền tạo/xóa database (POSTGRES_USER mặc định của Compose có quyền này).
Log nằm trong `.artifacts/week3/`. Cần Docker Desktop đang chạy, Compose và .env đã cấu hình.

Kết quả thực tế ngày 08/12/2026:

- Build solution thành công, 0 cảnh báo/0 lỗi.
- Kiểm tra hồi quy tuần 1 và tuần 2 đạt; model không có thay đổi cần migration mới;
  `git diff --check` không có lỗi khoảng trắng.
- Đạt: đơn mẫu 115.000 VND, Pending, Location, đọc lại món/số lượng/ghi chú/thời gian;
  bỏ qua giá/tổng/trạng thái do client tự thêm; gọi thêm tạo đơn riêng.
- Đạt: lọc kết hợp bàn/lượt/khách/trạng thái, mới nhất trước, skip/take, kết quả rỗng;
  trả 400 cho bộ lọc sai và 404 cho đơn không tồn tại.
- Đạt: số lượng 0/âm/quá giới hạn, món sai/ngừng bán, bàn sai, giỏ rỗng/null,
  dòng null/trùng mã món, thiếu mã khách/UUID lượt, ghi chú dài và JSON sai.
- Đạt: tên/giá đơn cũ không đổi khi sửa menu; đơn mới dùng giá decimal mới.
- Đạt: lỗi khi insert chi tiết rollback cả lượt mới, đơn và mọi chi tiết.
- Đạt: hai request đầu đồng thời cùng UUID chỉ tạo một lượt và hai đơn độc lập;
  tổng tiền vượt numeric(18,2) bị từ chối trước khi lưu.

Chưa tự stage/commit/push. Commit gợi ý: `feat: create orders with input validation`.
Chưa triển khai chuyển trạng thái hay publish RabbitMQ; đó là phạm vi các tuần tiếp theo.

## Tuần 4 — RabbitMQ và Kitchen Worker

### A. Broker, hợp đồng và publisher

Compose có thêm RabbitMQ 4 management, volume `bep-nha_rabbitmq_data`, AMQP port
5672 và giao diện quản trị http://localhost:15672 (chỉ bind 127.0.0.1).
`Restaurant.Messaging` là thư viện chung đầu tiên, hiện được cả API và Worker sử dụng:
hợp đồng NewOrderRequested, cấu hình RabbitMq và publisher RabbitMQ.Client 7.2.2.
Không tham chiếu project API từ Worker; Worker dùng Npgsql 10.0.4 cập nhật DB chung.

API commit đơn trước khi publish; thông điệp persistent, queue durable, có publisher
confirm và mandatory routing. Phản hồi 201 thêm `processingQueued` và `warning`:
true nghĩa broker đã xác nhận, không có nghĩa bếp đã xử lý. Nếu broker lỗi/timeout,
đơn vẫn lưu, trả id/lookupUrl và warning; không báo tạo đơn thất bại để tránh gọi lại
POST thành đơn trùng. Lấy trạng thái mới nhất qua GET /orders/{id}.

### B. Consumer và trạng thái

Chạy một Worker, prefetch 1, callback tuần tự và queue single-active-consumer.
Worker dùng UPDATE có điều kiện Pending → Preparing rồi mới ack. Giao lại cho đơn đã
Preparing/Ready/Cancelled sẽ bỏ qua an toàn; không tìm thấy đơn thì log và ack.
DB lỗi tạm thời: chưa ack thành công, chờ 2 giây rồi nack/requeue. Broker lỗi: Worker
thử kết nối lại mỗi 3 giây. JSON sai bị reject không requeue; DLQ để tuần 8.
FIFO là thứ tự thông điệp được broker nhận, không cam kết theo thời điểm commit DB
giữa các request đồng thời. Redelivery/retry có thể thay đổi thứ tự.

### Cấu hình và chạy PowerShell

Máy đang làm việc đã được bổ sung mật khẩu RabbitMQ ngẫu nhiên trong `.env`, không
đưa vào Git. Khi clone mới: copy `.env.example` và thay các mật khẩu mẫu. Khi nâng
từ tuần 3, thêm các khóa RabbitMQ từ `.env.example` vào `.env` hiện có, giữ nguyên
thông tin PostgreSQL; hai khóa RABBITMQ_PASSWORD và RabbitMq__Password phải khớp.
User/port tương ứng cũng phải khớp giữa Compose và ứng dụng .NET.

Terminal API, từ thư mục gốc:

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\scripts\Import-LocalEnvironment.ps1
docker compose up -d --wait postgres rabbitmq
dotnet build BepNha.slnx
dotnet run --project src/Order.Api --no-build --no-launch-profile -- --migrate
dotnet run --project src/Order.Api --no-build --no-launch-profile
```

Terminal Worker riêng, cũng từ thư mục gốc:

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\scripts\Import-LocalEnvironment.ps1
dotnet run --project src/Kitchen.Worker --no-build --no-launch-profile
```

Tạo đơn bằng đoạn PowerShell tuần 3 hoặc `requests/orders.http`; gọi lại GET theo
lookupUrl để thấy Preparing. Không có nút hoàn thành/hủy hay SignalR trong tuần này.
Đăng nhập management UI bằng RABBITMQ_USER/RABBITMQ_PASSWORD trong `.env` local.
Ứng dụng chạy trên Windows dùng RabbitMq__HostName=localhost; khi container hóa dùng
service name `rabbitmq`, port nội bộ 5672. Connection string nội bộ DB dùng `postgres`.
Chưa thay đổi schema, không có migration mới.

### Demo dừng Worker và phục hồi publish

1. Ctrl+C Terminal Worker. Tạo 2 đơn qua API, kiểm tra trạng thái Pending.
2. Chạy lại Worker: các đơn chờ tiếp tục sang Preparing, queue được ack.
3. Dùng script kiểm thử bên dưới để giao lại cùng payload/MessageId; Worker không cập nhật lặp.
4. Nếu broker dừng lúc tạo đơn, API trả 201 với processingQueued=false và warning.
   Bật lại broker rồi chạy lệnh sau ở Terminal đã nạp `.env` để phát lại tất cả Pending:

```powershell
docker compose up -d --wait rabbitmq
dotnet run --project src/Order.Api --no-build --no-launch-profile -- --republish-pending
```

Lệnh phát lại không tạo đơn mới, không tự đổi trạng thái. Đơn đã nằm trong queue
nhưng còn Pending có thể được gửi trùng; Worker xử lý an toàn. Nó cũng phát các đơn
Pending từ tuần 3 nếu còn trong DB. Không chạy POST lại để chữa lỗi publish.

**Giới hạn đến tuần 8:** chưa có outbox hoặc retry publisher nền. Crash giữa commit
và publish, publish timeout hoặc mất confirm có thể để đơn Pending chưa có message;
phải phát lại thủ công. Queue durable/persistent không giải quyết được khoảng trống
transaction giữa PostgreSQL và RabbitMQ. Chi tiết và hướng hoàn thiện ở
[messaging-tuan-4.md](docs/messaging-tuan-4.md).

### Kiểm thử tuần 4

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-Week4.ps1
# Thêm thử ngắt broker thật, sau đó khôi phục:
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-Week4.ps1 -StopBroker
```

Build Debug trước. Script dùng API port 5194, DB/queue riêng có UUID rồi tự dọn;
không xử lý đơn demo. `-StopBroker` tạm dừng broker chung của Compose, khôi phục trước
khi thoát; chỉ chạy khi đang demo/kiểm thử. Log nằm trong `.artifacts/week4/`.
Script tuần 3 được chỉnh dùng port broker không hoạt động để không gửi message của
database kiểm thử vào queue demo; nó vẫn kiểm tra hợp đồng DB/HTTP và lỗi publish an toàn.

Kết quả thực tế ngày 09/12/2026 (RabbitMQ 4.4.1): build 0 cảnh báo/0 lỗi; API xác nhận message persistent;
queue durable/single-active; Worker tiếp nhận tuần tự, dừng/bật tiếp tục xử lý;
redelivery và publish lại cùng MessageId chỉ chuyển trạng thái một lần; Cancelled
không bị phục hồi. Thử dừng broker: API vẫn trả mã đơn và warning, phát lại Pending
thành công; Worker reconnect và publisher API hoạt động lại sau khi broker bật.
Đã đạt thử DB lỗi tạm thời (nack/requeue rồi tiếp tục), JSON hỏng (reject, không khóa
queue), hồi quy tuần 1/3 và kiểm tra không có thay đổi model cần migration mới.
Compose config hợp lệ; PostgreSQL/RabbitMQ được để lại healthy; DB/queue thử đã dọn.

Chưa stage/commit/push. Hai commit gợi ý:

- `feat: publish new orders to RabbitMQ`: Messaging, API, Compose, cấu hình và điều chỉnh test tuần 3.
- `feat: process queued orders in kitchen worker`: Worker, test tuần 4 và tài liệu.

## Tuần 5 — Giao diện khách tại bàn

### A. Thực đơn và giỏ món

Restaurant.Web dùng HTML/CSS/JavaScript thuần: nền kem, xanh lá đậm, danh mục và tìm
món, ảnh minh họa local có ghi nguồn. Desktop/tablet có giỏ bên cạnh; mobile có thanh
giỏ cố định phía dưới và giỏ dạng hộp trượt, hỗ trợ Escape và bàn phím.
Có tăng/giảm, sửa số lượng, xóa, ghi chú đơn và từng món, tổng tiền **tạm tính**.
Món/giá/danh mục lấy GET /menu, không dùng các con số trong ảnh thiết kế.

### B. Gửi và xem đơn

Gửi POST /orders có bàn, UUID lượt, mã khách và món/số lượng/ghi chú. Nút gửi và thao
tác giỏ bị khóa trong request. Thành công hiển thị mã và **tổng chính thức từ server**,
xóa giỏ rồi tải lại đơn. Validation 400/409 giữ giỏ và hiện lỗi. Mất phản hồi, timeout
hoặc lỗi 5xx giữ giỏ và khóa gửi lại, lưu dấu chưa rõ kết quả qua reload; người dùng
phải kiểm tra đơn rồi xác nhận bỏ giỏ hoặc chủ động mở lại gửi, không tự POST lần nữa.

`?table=1` đến `?table=5` chọn bàn demo. Lượt khách/giỏ lưu trong localStorage riêng
cho từng bàn; tải lại trang vẫn đúng lượt. Tab “Đơn của bàn” lọc theo cả bàn, UUID lượt
và mã khách, hiển thị tối đa 100 đơn gần nhất, dùng tổng và trạng thái từ API.
“Bắt đầu lượt khách mới” có xác nhận, tạo UUID mới và xóa giỏ; không xóa đơn cũ trên DB.
Polling mặc định 10 giây, không chồng request; tạm dừng khi tab ẩn, dọn timer/request
khi pagehide và tải lại khi trở về. Chưa có SignalR hoặc thao tác hủy/hoàn thành.

### Chạy trên PowerShell

Mở Docker Desktop. Từ thư mục gốc, Terminal API:

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\scripts\Import-LocalEnvironment.ps1
docker compose up -d --wait postgres rabbitmq
dotnet build BepNha.slnx
dotnet run --project src/Order.Api --no-build --no-launch-profile -- --migrate
dotnet run --project src/Order.Api --no-build --no-launch-profile
```

Terminal Worker (nạp `.env` tương tự), chạy:

```powershell
dotnet run --project src/Kitchen.Worker --no-build --no-launch-profile
```

Terminal Web (nạp `.env` tương tự), chạy:

```powershell
dotnet run --project src/Restaurant.Web --no-build --no-launch-profile
```

Mở hai tab: **http://localhost:5103/?table=1** và **http://localhost:5103/?table=2**.
Chọn 2 cơm gà + 1 trà đào: tạm tính theo seed 115.000đ; gửi rồi xem tổng server.
Để thử Pending, dừng Worker; bật lại để thấy Preparing qua polling.

### Cấu hình và ảnh

- `Services:OrderApiUrl` trong Web: URL trình duyệt gọi API, mặc định http://localhost:5101.
- `Cors:AllowedOrigins` trong API: chỉ cho origin Web, mặc định http://localhost:5103;
  thay bằng biến `Cors__AllowedOrigins__0` khi đổi host/port (không thêm path).
- `Restaurant:DefaultTable`, `TableCount`, `PollSeconds` trong Web: 1, 5, 10.
  Biến môi trường tương ứng có trong `.env.example`; polling tối thiểu 5 giây.
- `/config` chỉ công khai URL/cấu hình giao diện, không trả mật khẩu hoặc connection string.
- 10 ảnh JPEG Commons lưu trong `wwwroot/images/menu`, khoảng 1,6 MB; ghi công và
  giấy phép tại nút “Nguồn ảnh minh họa” và [tài liệu nguồn ảnh](docs/nguon-anh-mon.md).
  Ảnh là minh họa, không phải ảnh chụp quán. Món có ImageUrl riêng từ DB được ưu tiên;
  nếu vẫn dùng placeholder tuần 2, Web bổ sung ảnh theo ID seed, không sửa dữ liệu DB.

### Kiểm thử tuần 5 và kết quả 12/12/2026

```powershell
# Sau build Debug: kiểm tra HTTP/CORS, ảnh và hai bàn trên DB/queue tạm, tự dọn:
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-Week5.ps1
```

Kiểm tra trình duyệt tự động tùy chọn dùng Microsoft.Playwright trong project test
riêng, không thêm dependency vào ứng dụng hoặc solution chính; dùng Edge đã cài trên
Windows, không cần cài browser khác. Mở Terminal thứ nhất:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-Week5.ps1 -Preview
```

Terminal thứ hai, từ thư mục gốc:

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\scripts\Import-LocalEnvironment.ps1
dotnet run --project tests/Restaurant.Web.BrowserChecks
Set-Content .artifacts/week5/stop stop
```

Chỉ chạy BrowserChecks với preview tạm; script thử cả sửa giá DB, mất phản hồi và
khởi động Worker nên không trỏ vào database demo. Đóng preview bằng file `stop` như
trên hoặc Ctrl+C; script dừng tiến trình do nó tạo, xóa DB/queue riêng. Ảnh kiểm tra
và log nằm trong `.artifacts/week5/`, được gitignore.

Đã kiểm tra thực tế:

- Build solution: 0 cảnh báo/0 lỗi. CORS cho Web, không cho origin lạ; 10 ảnh và ghi công tải đúng.
- Kiểm tra khởi động độc lập tuần 1 đạt; không có thay đổi model cần migration;
  git diff --check đạt. Môi trường thử đã dọn, DB/queue demo giữ nguyên.
- Trình duyệt Edge: bàn 1/bàn 2 giữ giỏ/lượt riêng, tìm kiếm/danh mục, ghi chú,
  tăng/giảm và reload giữ đúng giỏ.
- Khóa request gửi lặp: chỉ một đơn được lưu. Giá DB đổi sau khi tải trang: tạm tính
  115.000đ nhưng server tính 117.000đ; giao diện hiển thị đúng 117.000đ.
- Đơn từng bàn/lượt đúng, bắt đầu lượt mới không ảnh hưởng bàn khác.
- Mất phản hồi **sau commit thật**: reload vẫn giữ cảnh báo/giỏ, khóa gửi lại; đối chiếu
  đơn đã lưu rồi bỏ giỏ không tạo đơn trùng. Lỗi món ngừng bán giữ giỏ và hiện lỗi.
- Worker thật chuyển Preparing, giao diện nhận qua polling. Timer dừng khi pagehide,
  tiếp tục sau pageshow. Không có JavaScript exception chưa xử lý.
- Đã xem ảnh desktop 1440px, tablet 1024px và mobile 390px; giỏ mobile dùng được,
  không có tràn ngang. Môi trường ban đầu thiếu tài nguyên WSL; sau khi Docker được
  người dùng bật lại, toàn bộ kiểm thử tích hợp và trình duyệt ở trên đã đạt.

Chưa stage/commit/push. Commit gợi ý:

- `feat: add table menu and cart interface`
- `feat: submit and track orders from table screen`
