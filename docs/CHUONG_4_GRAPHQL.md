# CHƯƠNG 4: XÂY DỰNG VÀ TÍCH HỢP GRAPHQL API

## 1. Mục tiêu

- Tìm hiểu GraphQL và cách truy vấn dữ liệu.
- Xây dựng endpoint GraphQL cho hệ thống quản lý thư viện.
- Cho phép Client lựa chọn các trường dữ liệu cần lấy.
- Kiểm tra trường dữ liệu không được hỗ trợ.
- Thực hiện truy vấn lồng và nhận kết quả JSON.

## 2. Các thành phần đã triển khai

### 2.1. GraphQL API

- Địa chỉ endpoint: `POST /graphql`.
- File xử lý: `src/Library.Api/SimpleGraphqlExecutor.cs`.
- File cấu hình API: `src/Library.Api/Program.cs`.
- Nhận truy vấn thông qua thuộc tính `query`.
- Trả về dữ liệu hoặc thông báo lỗi.

### 2.2. Các loại dữ liệu hỗ trợ

**Books:**
- id
- title
- author
- isbn
- totalCopies
- availableCopies
- reservationCount
- reservations

**Users:**
- id
- name
- email
- reservationCount
- reservations

**Reservations:**
- id
- userId
- bookId
- status
- createdAt

### 2.3. Truy vấn GraphQL mẫu

```graphql
query {
  books {
    id
    title
    availableCopies
  }
}
```

Truy vấn lồng:

```graphql
query {
  books {
    id
    title
    author
    reservationCount
    reservations {
      id
      status
      createdAt
    }
  }
}
```

## 3. Kiểm tra và xử lý lỗi

Hệ thống có kiểm tra:
- Truy vấn rỗng.
- Truy vấn không đúng cấu trúc được hỗ trợ.
- Không có trường dữ liệu được yêu cầu.
- Trường dữ liệu không được hỗ trợ.
- Trường không hợp lệ trong `reservations`.

Khi truy vấn không hợp lệ, API trả về lỗi HTTP 400 cùng nội dung thông báo.

## 4. Tích hợp Client

File thực hiện: `src/Library.Client/Program.cs`.

Client sử dụng `HttpClient` để gửi truy vấn đến `/graphql`, nhận phản hồi và hiển thị dữ liệu JSON.

Chương trình có ví dụ truy vấn danh sách sách và truy vấn thông tin sách kèm phiếu đặt mượn.

## 5. So sánh REST API và GraphQL

| Tiêu chí | REST API | GraphQL |
|---|---|---|
| Cách truy vấn | Nhiều endpoint | Một endpoint |
| Lựa chọn trường | Theo cấu trúc API | Client chọn trường |
| Dữ liệu trả về | Theo cấu trúc định sẵn | Theo truy vấn |
| Truy vấn lồng | Có thể cần nhiều yêu cầu | Hỗ trợ truy vấn lồng |

## 6. Kết luận

Đã triển khai một bộ xử lý GraphQL đơn giản cho hệ thống quản lý thư viện, tích hợp endpoint `/graphql` và Client gửi truy vấn, nhận kết quả JSON.

Phần triển khai hiện hỗ trợ một tập con cú pháp GraphQL theo các trường được định nghĩa trong chương trình, chưa phải máy chủ GraphQL đầy đủ theo đặc tả chuẩn.