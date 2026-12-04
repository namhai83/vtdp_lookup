# VtdpLookup — khung M1

Công cụ tra cứu chỉ đọc theo S/N trên hệ thống web nội bộ, dùng Playwright (.NET 10).

## 1. Cài đặt (một lần)

```powershell
cd VtdpLookup
dotnet build
# Cài trình duyệt cho Playwright (chạy từ thư mục build)
pwsh bin\Debug\net10.0\playwright.ps1 install chromium
```

Nếu không có `pwsh`, dùng `powershell` thay thế.

## 2. Việc cần làm trước khi chạy được

`appsettings.json` đang có các giá trị `TODO`. Cần điền:

| Trường | Ý nghĩa | Cách lấy |
|---|---|---|
| `LoginUrl`, `SearchUrl` | Địa chỉ trang đăng nhập và trang tìm kiếm, `{sn}` là chỗ thay mã | Mở hệ thống trên trình duyệt và copy URL |
| `LoginPathFragment` | Chuỗi nằm trong URL trang đăng nhập (ví dụ `login`, `sso`) | Xem URL khi bị chuyển về trang đăng nhập |
| `SearchInput` | CSS selector của ô tìm kiếm | F12 → chuột phải vào ô tìm kiếm → Copy → Copy selector |
| `ResultRow` | CSS selector của dòng kết quả đầu tiên | F12 → chuột phải vào dòng kết quả → Copy selector |

Nếu không tự tìm được selector, gửi cho mình đoạn HTML của ô tìm kiếm và dòng kết quả (đã che thông tin nhạy cảm) để mình điền.

Đặt biến môi trường cho chế độ Gemini (chỉ cần khi chạy eval):

```powershell
setx GOOGLE_API_KEY "khóa-của-bạn"
```

Không đặt khóa trong `appsettings.json`.

## 3. Chạy thử theo thứ tự

```powershell
# Bước 1: đăng nhập thủ công có MFA, phiên được lưu vào profile
dotnet run -- login oneBSS

# Bước 2: tra cứu chỉ đọc
dotnet run -- lookup oneBSS SN-THAT-CUA-BAN

# Bước 3 (tùy chọn): so sánh chất lượng mô hình trên dữ liệu giả lập
dotnet run -- eval ollama
dotnet run -- eval gemini
```

Với chế độ `ollama`, cần cài Ollama trên Windows và tải mô hình trước: `ollama pull qwen2.5:3b`.

## 4. Các điểm thiết kế quan trọng

- **Phiên đăng nhập:** mỗi hệ thống có một thư mục profile trong `%LOCALAPPDATA%\VtdpAgent\profiles`. Khi phiên hết hạn, lệnh `lookup` báo lỗi và bạn chạy lại `login`.
- **Chỉ đọc:** mọi request không phải GET tới host hệ thống bị chặn ở tầng mạng. Nếu ô tìm kiếm dùng form POST, chương trình sẽ không tìm được kết quả và cần thêm ngoại lệ có kiểm soát.
- **Không có LLM trong luồng tra cứu thật:** S/N được kiểm tra bằng regex. Do đó dữ liệu thật không đi qua bất kỳ API nào.
- **Chế độ cloud chỉ cho eval:** `eval gemini` chỉ chạy được với bộ dữ liệu có `"synthetic": true`. Chương trình từ chối nếu thiếu cờ này.
- **Ảnh chụp và log:** mỗi lần tra cứu thành công lưu một ảnh trong `%LOCALAPPDATA%\VtdpAgent\logs`.

## 5. Hạn chế đã biết

- Kiểm tra đăng nhập chỉ dựa trên URL, có thể cần điều chỉnh theo hệ thống thật.
- Chưa xử lý trường hợp một S/N xuất hiện nhiều dòng; hiện chỉ đọc dòng đầu tiên.
- Chưa đọc số liệu theo thời điểm từ trang chi tiết (drill-down). Phần này sẽ làm ở bước sau, sau khi xác nhận hệ thống có phản hồi JSON nội bộ hay không.
- Chưa được biên dịch hoặc chạy thử: mã được viết mà không có .NET SDK trong môi trường soạn thảo, nên có thể cần sửa vài lỗi nhỏ khi build lần đầu.
