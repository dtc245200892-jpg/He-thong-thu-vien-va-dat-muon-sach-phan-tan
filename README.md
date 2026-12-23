# He thong thu vien va dat muon sach phan tan

Du an mau theo De tai 20, gom REST API (FastAPI), PostgreSQL, RabbitMQ va worker xu ly yeu cau dat muon bat dong bo.

## Chay toan bo bang Docker

Can cai Docker Desktop va bat Docker Engine. Tai thu muc du an, chay:

```bash
docker compose up --build
```

API: <http://localhost:8000>  
Swagger UI: <http://localhost:8000/docs>  
RabbitMQ Management: <http://localhost:15672> (tai khoan `guest`, mat khau `guest`)
API va worker trong Docker dung tai khoan noi bo `library/library` de ket noi AMQP.

Du lieu thu nghiem duoc tao khi API khoi dong: hai nguoi dung (ID 1, 2) va ba dau sach (ID 1-3). API va worker dung chung PostgreSQL. Yeu cau dat muon duoc ghi cung outbox trong mot giao dich, sau do worker day vao RabbitMQ va cap nhat trang thai.

## Chuc nang

- Tim danh sach sach theo ten, tac gia, ISBN; xem chi tiet va so ban con.
- Tao sach va nguoi dung.
- Gui yeu cau dat muon; trang thai ban dau la `Pending`.
- Worker kiem tra ton kho, giam so ban con va chuyen sang `Reserved`, hoac chuyen sang `Rejected` neu het sach.
- Message loi du lieu bi loai bo; loi xu ly tam thoi duoc dua lai vao queue de thu lai, tranh mat yeu cau.
- Tra cuu trang thai yeu cau va danh sach yeu cau cua mot nguoi dung.
- Chuyen `Reserved` sang `Borrowed`; chuyen `Borrowed` sang `Returned` va cong lai ton kho.
- Outbox giup khong that lac yeu cau neu RabbitMQ tam thoi mat ket noi; xu ly message co tinh idempotent.

Trang thai hop le: `Pending`, `Reserved`, `Rejected`, `Borrowed`, `Returned`.

## API chinh

| Method | Endpoint | Mo ta |
| --- | --- | --- |
| GET | `/books?q=clean` | Tim sach |
| GET | `/books/{id}` | Chi tiet sach va ton kho |
| GET | `/books/{id}/availability` | Kiem tra kha dung |
| POST | `/books` | Them sach |
| POST | `/users` | Tao nguoi dung |
| POST | `/reservations` | Gui yeu cau dat muon (202 Accepted) |
| GET | `/reservations/{id}` | Xem trang thai yeu cau |
| GET | `/users/{userId}/reservations` | Danh sach yeu cau cua nguoi dung |
| POST | `/reservations/{id}/borrow` | Xac nhan da muon |
| POST | `/reservations/{id}/return` | Xac nhan da tra |

## Thu nhanh

Tao yeu cau dat sach dau tien cho nguoi dung dau tien:

```bash
curl -X POST http://localhost:8000/reservations \
  -H "Content-Type: application/json" \
  -d '{"user_id":1,"book_id":1}'
```

Phan hoi tra ve ma yeu cau va trang thai `Pending`. Worker xu ly bat dong bo; goi `GET /reservations/{id}` de xem ket qua. Khi da `Reserved`, co the goi endpoint `/borrow`, sau do `/return`.

## Chay test nghiep vu

```bash
python -m pip install -r requirements.txt
python -m pytest -q
```

Test bao phu dat thanh cong, het ton, chuyen trang thai, du lieu can du va xu ly message lap lai.

## Tieu chi nghiep vu da dam bao

- Khong cho muon khi sach het ban.
- Xu ly trung message khong giam ton kho hai lan.
- Chi cho phep chuyen `Reserved` sang `Borrowed` va `Borrowed` sang `Returned`.
- Tra sach tu dong tang lai so ban kha dung.
- Khong them sach hoac nguoi dung khi ISBN/email da ton tai.
- Xac thuc gia tri dau vao sach va nguoi dung.
- Email nguoi dung phai dung dinh dang; ten, ten sach, tac gia va ISBN khong duoc de trong hoac chi gom khoang trang.

Docker Compose la cach chay day du ca PostgreSQL va RabbitMQ.

## Noi dung chuong 6: xu ly bat dong bo bang hang doi

Ban dat muon o `/reservations` luon tra ve HTTP `202 Accepted` va trang thai ban dau `Pending`.
API luu yeu cau cung mot `OutboxEvent` trong cung transaction PostgreSQL. Vong lap gui
outbox se dong goi thong tin vao RabbitMQ; worker nhan va xu ly sau, nen API khong cho
ket qua kiem tra ton kho.

Truong `priority` trong request dat muon co gia tri mac dinh `5`, cho phep trong khoang
`1-10`. Outbox day thong diep JSON va dat cung muc uu tien vao message property cua
RabbitMQ. Hàng đợi `reservation_requests` duoc khai bao voi `x-max-priority=10`.

Vi du tao yeu cau uu tien cao:

```bash
curl -X POST http://localhost:8000/reservations \
  -H "Content-Type: application/json" \
  -d '{"user_id":1,"book_id":1,"priority":9}'
```

Worker dung ACK thu cong:

- Xu ly thanh cong: `basic_ack`, thong diep duoc loai khoi hang doi.
- Du lieu thong diep sai: `basic_nack(..., requeue=False)`, bo qua va ghi log.
- Loi tam thoi: `basic_nack(..., requeue=True)`, dua thong diep lai queue de thu lai.
- Xu ly trung: `process_reservation` chi thay doi Pending sang Reserved/Rejected mot lan;
  cac thong diep lap lai khong giam ton kho them lan nua.

Khong nen khoi dong nhieu worker voi muc dich quan sat cung mot thong diep: RabbitMQ
chia thong diep cho cac competing consumers, moi thong diep chi giao cho mot worker.
Dung fanout exchange rieng trong chuong 7 neu can phat mot su kien cho nhieu worker
log, thong bao va thanh phan khac cung nhan thong diep.