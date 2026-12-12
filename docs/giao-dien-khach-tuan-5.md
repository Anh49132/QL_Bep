# Giao diện khách — tuần 5

## Luồng và trách nhiệm

Restaurant.Web phục vụ HTML/CSS/JS và `/config`. Trình duyệt gọi Order.Api trực tiếp
qua URL cấu hình; API chỉ bật CORS cho origin Web được khai báo. Không thêm proxy,
framework frontend hoặc project dùng chung. Tên, giá, danh mục lấy từ `/menu`.
Ảnh local bổ sung cho placeholder theo ID seed, có metadata/nguồn/giấy phép riêng.

Giao diện bám ảnh tham khảo Bếp Nhà, nhưng số món, giỏ, tổng và trạng thái là dữ liệu
thực. Màn hình bếp trong ảnh tham khảo chưa triển khai ở tuần này.

| Vùng | Chức năng |
|---|---|
| Header | Thương hiệu, bàn demo, Thực đơn / Đơn của bàn, trạng thái đồng bộ từ API |
| Thực đơn | Danh mục từ DB, tìm tên, ảnh minh họa, giá, thêm món |
| Giỏ | Tăng/giảm/sửa số lượng/xóa, ghi chú món và đơn, tổng tạm tính, gửi |
| Đơn | UUID lượt hiện tại + bàn + mã khách, trạng thái Việt hóa, tổng server, chi tiết |
| Mobile | Nút giỏ cố định; drawer modal, backdrop, Escape và giữ focus trong giỏ |

`index.html` là bố cục; `styles.css` là responsive/style; `app.js` xử lý trạng thái,
DOM, API và lifecycle. Nội dung API/ghi chú dùng textContent, không ghép vào innerHTML.
Mọi quyết định giá, bàn hợp lệ, lượt, món đang bán và transaction vẫn nằm ở API.

## Bàn và lượt

Query `table` phải là số nguyên 1..TableCount; không có query dùng DefaultTable.
localStorage key `bepnha:v1:table:<số bàn>` giữ version, sessionId (UUID), customerCode,
cart, notes và pending. Bàn 1/2 trong cùng trình duyệt có key riêng. Khi gọi thêm món
giữ lượt; lượt mới có UUID/mã khách mới, chỉ xóa giỏ/cache hiển thị, không xóa DB.
Lượt mới không gọi API đóng lượt cũ; quản lý lượt đầy đủ chưa thuộc phạm vi demo này.

localStorage phục vụ demo và phục hồi giao diện, không phải cơ chế đăng nhập/phân
quyền. Hai tab cùng bàn đồng bộ qua storage event; nên dùng một màn hình đặt món
cho mỗi bàn. Tab khác bàn không ghi đè dữ liệu nhau. Dữ liệu cũ không hợp lệ hoặc
storage bị chặn được báo lỗi; không gửi đơn khi chưa lưu được trạng thái.

## Gửi đơn

1. Kiểm tra giỏ có món/giá, chưa sending/pending chưa rõ kết quả.
2. Đặt sending đồng bộ ngay khi click, lưu pending trước khi fetch; khóa nút/giỏ.
3. Gửi đúng các trường tableNumber/tableSessionId/customerCode/items/notes, không gửi giá.
4. Response xác nhận có id/code/total: hiển thị tổng server, xóa giỏ/pending, tải lại
   đơn mới từ API. Không dùng phép tính của browser để thay tổng chính thức.
5. 400/409 hoặc lỗi 4xx rõ ràng: giữ giỏ, bỏ pending, hiện thông báo validation.
6. Network/timeout/5xx hoặc response không đọc được: giữ pending và giỏ qua reload,
   chưa cho gửi lại. Timeout request mặc định 15 giây.

Mất kết nối không chứng minh POST thất bại. Màn hình yêu cầu kiểm tra đơn, sau GET
thành công mới mở lựa chọn “Đã thấy đơn, bỏ giỏ này” hoặc “Đã kiểm tra, mở lại nút
gửi”. Cả hai có xác nhận; không lựa chọn nào tự POST. Kiểm tra trong lúc POST còn
đang gửi không được tính là đã đối chiếu kết quả sau lỗi.

Đây không phải idempotency key phía server. Nếu người dùng chủ động mở lại gửi khi
yêu cầu cũ vẫn xử lý, vẫn có thể tạo đơn trùng; giao diện giải thích rõ điều đó.
Nút bắt đầu lượt mới/chọn bàn cũng bị khóa khi chưa rõ kết quả để không mất bối cảnh.

Nếu processingQueued=false nhưng POST đã xác nhận id, đơn vẫn thành công và giỏ
được xóa; warning từ API được hiển thị. Không gửi lại đơn để chữa lỗi RabbitMQ;
dùng quy trình phát lại Pending của tuần 4.

## Tra cứu và polling

Lọc đồng thời tableNumber/tableSessionId/customerCode, lấy tối đa 100 mới nhất.
Tên/giá lịch sử, subtotal, total và status dùng DTO server. Trạng thái Pending,
Preparing, Ready, Cancelled có nhãn tiếng Việt; Preparing màu cam.

Polling dùng setTimeout sau khi GET trước hoàn tất, mặc định 10 giây/tối thiểu 5.
Manual reload dùng cùng cơ chế chống request chồng. Mỗi lần đổi lượt bỏ response cũ,
không cho dữ liệu lượt trước lọt sang lượt mới. Sau POST thành công, hủy/đợi GET cũ
rồi đọc lại để không nhận một ảnh chụp đơn trước thời điểm commit.

visibilitychange dừng polling khi tab ẩn, tải lại khi hiện. pagehide hủy timer và
request; pageshow phục hồi sau bfcache. Marker POST đã được lưu trước đó nên đóng
trang trong khi gửi vẫn giữ tình huống chưa rõ kết quả cho lần mở lại.

## Kiểm thử

Script PowerShell tạo DB/queue tạm, API 5195, Web 5196. BrowserChecks dùng Edge
headless thật, kiểm tra hai tab, cart, storage, số tiền server, lỗi và responsive.
Phép thử mất phản hồi cho request đi tới API/DB thật rồi abort phía browser, sau đó
kiểm tra marker vẫn còn qua reload và DB chỉ có một đơn. Phép thử giá sửa DB **tạm**
sau khi browser tải menu để chứng minh tổng hiển thị là server tính.

Tệp điều khiển preview trong `.artifacts/week5`: `run-worker` bật Worker, `pause-api`
tạm dừng API, bỏ `pause-api` bật lại; `stop` dọn preview. Không dùng các điều khiển
này với dịch vụ demo đang chạy riêng. Quy trình đầy đủ và kết quả thật trong README.

Ảnh/giấy phép: [nguồn ảnh món](nguon-anh-mon.md).
Kiểm thử trình duyệt dùng [Playwright .NET library](https://playwright.dev/dotnet/docs/library).
