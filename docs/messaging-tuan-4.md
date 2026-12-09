# Messaging tuần 4

## Thành phần đã triển khai

```mermaid
sequenceDiagram
    participant Client
    participant API as Order.Api
    participant DB as PostgreSQL
    participant MQ as RabbitMQ: kitchen.orders
    participant Worker as Kitchen.Worker
    Client->>API: POST /orders
    API->>DB: Transaction lưu lượt + đơn Pending + chi tiết
    DB-->>API: Commit
    API->>MQ: NewOrderRequested (persistent, mandatory)
    MQ-->>API: Publisher confirm
    API-->>Client: 201, id, lookupUrl, processingQueued
    MQ->>Worker: Delivery (prefetch 1, autoAck=false)
    Worker->>DB: UPDATE Orders SET Preparing WHERE Id=@id AND Status=Pending
    DB-->>Worker: Commit, số dòng thay đổi
    Worker->>MQ: Ack sau DB thành công
    Client->>API: GET /orders/{id}
    API->>DB: Đọc trạng thái mới nhất
    API-->>Client: Preparing
```

Queue yêu cầu: `kitchen.orders`, durable=true, exclusive=false, autoDelete=false,
x-single-active-consumer=true. API và Worker khai báo cùng cấu hình, không dùng queue
này cho Notification Service. Chưa triển khai exchange/queue sự kiện trạng thái hoặc
SignalR; phần đó thuộc tuần 7. Vì vậy chưa có bảo đảm phát sự kiện Preparing ở tuần 4.

## Hợp đồng NewOrderRequested

Body JSON UTF-8 dùng đúng tên thuộc tính PascalCase của hợp đồng chung:

```json
{
  "MessageId": "d11cd3b7-a442-4d0b-b3e1-f35693ce5e3a",
  "OrderId": "d11cd3b7-a442-4d0b-b3e1-f35693ce5e3a",
  "OccurredAt": "2026-12-09T08:00:00+00:00"
}
```

MessageId bằng UUID đơn vì hiện mỗi đơn chỉ có một yêu cầu tiếp nhận; phát lại giữ
nguyên định danh này. OccurredAt lấy thời điểm tạo đơn UTC. BasicProperties có
message_id, content_type=application/json, type=NewOrderRequested, timestamp và
delivery_mode=2. Không gửi giỏ/giá trong message; Worker đọc DB làm nguồn trạng thái.

Publisher dùng kết nối/channel sống lâu, SemaphoreSlim để không publish đồng thời
trên cùng channel. Bật publisher confirmation tracking và await BasicPublishAsync;
mandatory=true để phát hiện không route được. Timeout mặc định 5 giây; sau lỗi reset
kết nối để lần publish sau thử lại. Kết quả confirm bị mất có thể gây giao trùng.

## Consumer và tính nhất quán

Một Worker hoạt động, prefetch 1 và consumer dispatch concurrency 1. Nếu vô tình chạy
thêm Worker, single-active-consumer giữ các consumer khác chờ. Chỉ cam kết thứ tự
broker giao trong demo; không cam kết thứ tự DB tuyệt đối hoặc exactly-once.

Worker dùng Npgsql với SQL có tham số. Một UPDATE autocommit có điều kiện thực hiện
kiểm tra trạng thái và cập nhật trong cùng thao tác. Chỉ một thao tác thắng khi cạnh
tranh với cập nhật có điều kiện khác; không có khoảng hở SELECT rồi UPDATE vô điều kiện.
Nếu 0 dòng đổi, đọc lại trạng thái để log và ack (Preparing/Ready/Cancelled hoặc NotFound).
Không dùng MessageId ledger riêng vì kiểm tra trạng thái đơn đã đủ cho bước tiếp nhận này.

Nếu DB/ack lỗi: log OrderId/MessageId, chờ 2 giây rồi nack/requeue; khi channel đóng,
broker giao lại message chưa ack. Nếu DB đã commit Preparing rồi Worker chết trước ack,
lần giao lại thấy Preparing và không cập nhật lặp. Khi mất broker, outer loop tạo lại
kết nối sau 3 giây, kể cả lỗi kết nối đầu tiên. Tất cả instance dùng cùng DB/schema.

JSON/định danh/thời điểm sai: reject không requeue để không khóa queue mãi. Hiện chưa
có DLQ, message sai bị bỏ và chỉ còn log. Lỗi DB vĩnh viễn với message đúng có thể
lặp vô hạn và chậm luồng; retry giới hạn/DLQ là phần cần hoàn thiện tuần 8.

## Lỗi publish sau commit

POST vẫn trả 201 vì đơn đã được lưu. Hai trường bổ sung:

```json
{
  "processingQueued": false,
  "warning": "Đơn đã lưu nhưng chưa xác nhận đưa vào queue. Hãy tra cứu đơn, không gửi lại; người vận hành cần phát lại đơn Pending."
}
```

Không xác nhận không đồng nghĩa chắc chắn chưa đến broker. Đơn có thể còn Pending
chưa có message hoặc đã có message nhưng mất confirm. Client dùng id/lookupUrl để
tra cứu; trạng thái trong response tạo đơn là snapshot Pending, Worker có thể đã
chuyển Preparing ngay sau đó. processingQueued=true chỉ nói broker đã confirm.

Người vận hành khôi phục broker và chạy `--republish-pending`. Lệnh đọc tất cả Pending
theo CreatedAt/Id tăng dần, publish lại, thoát lỗi nếu một publish thất bại. Nó không
biết đơn nào đã gửi trước đây, nên có thể tạo bản sao; consumer chịu được bản sao.
Nếu không chạy lệnh này, Worker chỉ tiêu thụ queue, không tự quét các đơn bị mất publish.

Tuần 8: lưu outbox cùng transaction đơn/thay đổi trạng thái, publisher nền retry với
confirm và đánh dấu đã gửi; kiểm tra crash trước/sau publish, broker/DB tạm dừng,
thêm retry giới hạn/DLQ theo nhu cầu. Đồng thời bảo đảm sự kiện trạng thái không mất
khi DB đã đổi mà publish sự kiện thất bại. Tuần 4 chưa có các bảo đảm này.

## Kiểm tra

`scripts/Test-Week4.ps1` tạo database/queue riêng, kiểm tra payload/persistent/durable,
requeue delivery, publish bản sao, dừng/bật Worker, trạng thái kết thúc và DB lỗi tạm.
HTTP management chỉ dùng kiểm thử; producer thực dùng AMQP client. Tùy chọn StopBroker
kiểm tra DB commit thành công nhưng publish thất bại và phục hồi thủ công, không tạo lại đơn.

Nguồn chính thức: [RabbitMQ .NET client](https://www.rabbitmq.com/client-libraries/dotnet-api-guide),
[publisher confirms](https://www.rabbitmq.com/tutorials/tutorial-seven-dotnet),
[consumer acknowledgements](https://www.rabbitmq.com/docs/confirms).
