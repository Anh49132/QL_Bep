# Hợp đồng API đơn hàng — tuần 3

Từ tuần 4, response tạo đơn thêm processingQueued/warning và Worker có thể chuyển
Preparing ngay sau khi tạo; xem [messaging tuần 4](messaging-tuan-4.md).

Base URL local: `http://localhost:5101`. JSON dùng camelCase; giá VND dạng số decimal.
Mã `id` là UUID dùng cho đường dẫn tra cứu; `code` là chuỗi 32 ký tự dùng nhận diện đơn.
Các endpoint không trả entity/navigation EF, chỉ DTO cần thiết.

## A. POST /orders

```json
{
  "tableNumber": 1,
  "tableSessionId": "38c28f42-8582-4fd9-bd73-62a1ea642f62",
  "customerCode": "KHACH-DEMO-01",
  "notes": "Mang cùng lúc",
  "items": [
    { "menuItemId": 1, "quantity": 2, "notes": "Ít cơm" },
    { "menuItemId": 9, "quantity": 1, "notes": "Ít đá" }
  ]
}
```

- tableNumber: số nguyên dương, phải có trong DB (seed 1–5).
- tableSessionId: UUID khác rỗng, do client tạo cho mỗi lượt khách. UUID chưa có sẽ
  được tạo cùng transaction với đơn; UUID đã có phải khớp bàn, customerCode và chưa kết thúc.
- customerCode: bắt buộc, 1–80 ký tự sau trim. Khi dùng lượt có sẵn, server kiểm tra
  khớp rồi lấy mã từ DB để lưu bản chụp vào đơn. Phân biệt hoa/thường.
- items: 1–100 dòng, không null; mã món dương/tồn tại/đang bán; quantity nguyên 1–1000.
  Mã món lặp bị từ chối, hãy gộp số lượng vào một dòng.
- notes ở đơn và từng món là tùy chọn, tối đa 1000 ký tự trước trim.
- Tổng tiền phải nằm trong numeric(18,2). Server đọc giá một lần từ DB và dùng cùng
  giá đó cho tổng và chi tiết; không dùng giá/tổng/trạng thái client gửi thêm.

Trả **201 Created**, header `Location: /orders/<UUID>`:

```json
{
  "id": "d11cd3b7-a442-4d0b-b3e1-f35693ce5e3a",
  "code": "c59707559599463588be8b99d939cff6",
  "status": "Pending",
  "total": 115000.00,
  "lookupUrl": "/orders/d11cd3b7-a442-4d0b-b3e1-f35693ce5e3a"
}
```

Lượt mới, đơn và chi tiết được lưu trong một transaction; nếu lỗi thì rollback toàn bộ.
Hai request đầu cùng UUID dùng INSERT ON CONFLICT có tham số để tránh tạo trùng lượt,
sau đó kiểm tra thông tin lượt đã lưu. Mỗi request hợp lệ tạo đơn độc lập, gồm cả khi
gửi lại cùng body. Đây chưa phải cơ chế chống gửi trùng khi mất kết nối; client cần
tra cứu đơn theo lượt trước khi tự gửi lại nếu kết quả request chưa rõ.
Lượt bàn phục vụ demo/lọc dữ liệu, chưa phải cơ chế xác thực quyền người gọi.

## B. GET /orders/{id}

UUID sai định dạng hoặc UUID rỗng trả 400. UUID hợp lệ nhưng không có đơn trả 404.
Đơn có thật trả 200:

```json
{
  "id": "d11cd3b7-a442-4d0b-b3e1-f35693ce5e3a",
  "code": "c59707559599463588be8b99d939cff6",
  "tableNumber": 1,
  "tableSessionId": "38c28f42-8582-4fd9-bd73-62a1ea642f62",
  "customerCode": "KHACH-DEMO-01",
  "createdAt": "2026-12-08T08:00:00+00:00",
  "status": "Pending",
  "notes": "Mang cùng lúc",
  "total": 115000.00,
  "items": [
    { "menuItemId": 1, "name": "Cơm gà", "unitPrice": 45000.00, "quantity": 2, "subtotal": 90000.00, "notes": "Ít cơm" },
    { "menuItemId": 9, "name": "Trà đào", "unitPrice": 25000.00, "quantity": 1, "subtotal": 25000.00, "notes": "Ít đá" }
  ]
}
```

name/unitPrice lấy từ bản chụp OrderItem; đổi thực đơn không làm thay đổi lịch sử.
createdAt lưu UTC. Đơn chưa nối queue nên giữ Pending ở tuần 3.

## GET /orders

Mọi bộ lọc là tùy chọn, kết hợp bằng AND:

| Query | Quy tắc |
|---|---|
| tableNumber | Số nguyên dương |
| tableSessionId | UUID khác rỗng |
| customerCode | Mã khách 1–80 ký tự sau trim, so khớp chính xác |
| status | Pending, Preparing, Ready, Cancelled; không phân biệt hoa/thường; không nhận chuỗi số |
| skip | Số nguyên không âm, mặc định 0 |
| take | Số nguyên 1–100, mặc định 50 |

Ví dụ: `/orders?tableNumber=1&tableSessionId=<UUID>&status=Pending&skip=0&take=20`.
Trả 200 với mảng DTO cùng cấu trúc chi tiết, sắp `createdAt DESC, id DESC` để ổn định
khi trùng thời điểm. Không có kết quả trả `[]`, kể cả bộ lọc bàn/lượt đúng định dạng
nhưng không có trong DB. Không có totalCount; client lấy trang tiếp bằng skip/take.
Phân trang offset dùng cho demo; dữ liệu mới thêm giữa hai lần lấy trang có thể làm
dịch trang. Không cam kết một ảnh chụp cố định xuyên nhiều request.

## Lỗi

| Status | Trường hợp |
|---|---|
| 400 | Input/query sai, giỏ rỗng, món không bán/không tồn tại, bàn không tồn tại khi tạo |
| 404 | GET UUID đơn hợp lệ nhưng không tồn tại |
| 409 | Lượt đã đóng hoặc không khớp bàn/mã khách |
| 500 | Lỗi hệ thống/DB ngoài dự kiến, ghi log và rollback; không coi là validation |

Lỗi nghiệp vụ dùng Problem Details tiếng Việt. Validation có dictionary errors:

```json
{
  "title": "Dữ liệu không hợp lệ.",
  "status": 400,
  "errors": { "items[0].quantity": ["Số lượng phải từ 1 đến 1000."] }
}
```

JSON không đọc được hoặc query sai kiểu do ASP.NET Core xử lý trả 400 dạng Problem
Details tổng quát, không nhất thiết có dictionary errors. Các giới hạn/schema đã có
từ tuần 2 nên không tạo migration tuần 3. Chưa thêm endpoint hủy, hoàn thành hay
thay đổi lượt bàn; các trạng thái mẫu khác chỉ xuất hiện khi triển khai tuần tiếp theo.

Tham khảo nền tảng: [EF Core transactions](https://learn.microsoft.com/en-us/ef/core/saving/transactions),
[Minimal API responses](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/responses?view=aspnetcore-10.0).
