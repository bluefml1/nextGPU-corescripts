# Test case phía người thuê (renter)

Bộ test case thủ công, kiểu hộp đen (black-box), cho máy cho thuê nextGPU, viết theo góc nhìn của người thuê (trình duyệt + phiên stream). Khi một case cần tạo lỗi hoặc trạng thái đặc biệt, cột **Điều kiện trước** ghi rõ việc operator cần làm trước; người thuê chỉ quan sát kết quả.

**Độ ưu tiên:** P1 = chặn go-live, P2 = quan trọng, P3 = nên có.

## Chuẩn bị test

- **Thiết bị người thuê:** PC Windows (Chrome, Edge), Mac (Safari), điện thoại Android hoặc iPhone, tay cầm Xbox/PlayStation.
- **Tài khoản:** Người thuê A và Người thuê B; mỗi người có tài khoản Steam / Garena riêng.
- **Máy:** một máy non-vendor và một máy vendor (`VENDOR_ID_ENABLED=yes`).
- **Quyền operator:** RDP bằng `NextGPU-Authority`, chỉ dùng để tạo lỗi theo cột điều kiện trước.
- **Mốc thời gian tham khảo:** auto-repair chạy mỗi phút; sửa toàn bộ (full repair) có thể mất vài phút; pairing có thể mất tối đa khoảng 3 phút; ổ `U:` được mount khoảng 22 giây sau khi đăng nhập.

## Ghi nhận kết quả

Mỗi lần chạy, ghi lại: **Ngày**, **Máy**, **Người test**, và với từng case ghi **Đạt / Không đạt / Bị chặn** kèm ghi chú (ảnh chụp màn hình hoặc đường dẫn log khi không đạt).

---

## 1. Đăng ký máy (góc nhìn người thuê với máy vừa đăng ký)

| ID | Test case | Điều kiện trước | Các bước | Kết quả mong đợi | Ưu tiên |
|---|---|---|---|---|---|
| REG-01 | Máy mới xuất hiện trong danh sách | Đã chạy xong `RegisterMachine_Beta.bat` và đã khởi động lại máy | 1) Mở portal người thuê 2) Tìm máy | Máy hiển thị trạng thái sẵn sàng, đúng tên, giá, cấu hình GPU/CPU/RAM | P1 |
| REG-02 | URL domain hoạt động | REG-01 | 1) Mở `https://{DOMAIN}/` từ mạng bên ngoài | Trang đăng nhập Moonlight Web tải qua HTTPS, không có cảnh báo chứng chỉ | P1 |
| REG-03 | Không cần pairing | REG-02 | 1) Đăng nhập 2) Xem host | Host đã được pair (không có biểu tượng khóa, không hỏi PIN); danh sách ứng dụng hiện ra | P1 |
| REG-04 | Danh sách game khớp với portal | Đã cài Playnite và đẩy game lên AWS | 1) So sánh danh sách game trên portal với danh sách ứng dụng trong Moonlight Web | Hai bên giống nhau; không thiếu, không thừa | P2 |
| REG-05 | Máy vendor hoạt động như máy thường | Đã đăng ký máy vendor | Lặp lại REG-01 đến REG-03 | Trải nghiệm người thuê giống máy non-vendor | P2 |
| REG-06 | Đăng ký lại máy | Operator đăng ký lại cùng một máy | 1) Tìm máy trên portal 2) Mở URL của máy | Chỉ có một mục trong danh sách; URL hoạt động; URL cũ không dẫn đến máy bị lỗi | P2 |
| REG-07 | Thông số hiển thị chính xác | REG-01 | 1) So sánh thông số trên portal với phần cứng thật | GPU, CPU, RAM khớp; điểm benchmark hợp lý | P3 |

## 2. Stream đầu-cuối (end-to-end)

| ID | Test case | Điều kiện trước | Các bước | Kết quả mong đợi | Ưu tiên |
|---|---|---|---|---|---|
| STR-01 | Đăng nhập đúng tài khoản | Máy sẵn sàng | 1) Mở URL 2) Nhập đúng thông tin đăng nhập | Danh sách ứng dụng hiện Desktop và các game | P1 |
| STR-02 | Đăng nhập sai mật khẩu | — | 1) Nhập sai mật khẩu | Báo lỗi; không truy cập được host hay ứng dụng | P1 |
| STR-03 | Mở Desktop | STR-01 | 1) Bấm Desktop | Có hình trong khoảng 10 giây; không màn hình đen; thấy hình nền | P1 |
| STR-04 | Mở một game | STR-01 | 1) Bấm vào một game | Game mở toàn màn hình trong stream | P1 |
| STR-05 | Độ phân giải và FPS | — | 1) Chọn 1280×720, 1920×1080, 2560×1440, 3840×2160 ở 60 và 120 FPS 2) Stream với từng lựa chọn | Stream đúng độ phân giải đã chọn (không bị kéo giãn, cắt hay viền đen); FPS đúng | P1 |
| STR-06 | Âm thanh | STR-03 | 1) Phát video hoặc âm thanh trong game | Có tiếng, khớp hình, không rè | P1 |
| STR-07 | Bàn phím | STR-03 | 1) Gõ trong Notepad 2) Thử Alt+Tab, phím Win, Esc, các phím F | Mọi phím hoạt động; phím tắt tác động lên máy từ xa, không phải PC của người thuê | P1 |
| STR-08 | Chuột | STR-04 | 1) Di chuyển, click, cuộn 2) Chơi một game bắn súng (FPS) | Con trỏ đúng vị trí; click nhận; chuột bị khóa trong game | P1 |
| STR-09 | Tay cầm | Tay cầm cắm vào thiết bị người thuê | 1) Mở game hỗ trợ tay cầm | Nhận tay cầm; mọi nút, cần analog, cò đều hoạt động | P2 |
| STR-10 | Tương thích trình duyệt | — | Lặp lại STR-01 đến STR-08 trên Chrome, Edge, Firefox, Safari và điện thoại | Chạy được trên mọi trình duyệt được hỗ trợ; trình duyệt không hỗ trợ có thông báo rõ ràng | P2 |
| STR-11 | Người thuê mất mạng | Đang stream | 1) Tắt Wi-Fi 10–30 giây 2) Bật lại | Stream tự kết nối lại (hoặc kết nối lại được); game vẫn đang chạy | P1 |
| STR-12 | Đóng tab rồi quay lại | Game đang chạy | 1) Đóng tab 2) Mở lại URL và mở lại đúng ứng dụng đó | Vào lại đúng game đang chạy; game không bị khởi động lại | P1 |
| STR-13 | Hai kết nối cùng lúc | Người thuê A đang stream | 1) Mở cùng URL từ thiết bị thứ hai | Kết nối thứ hai bị từ chối hoặc chiếm quyền gọn gàng; không crash, không đứng hình | P2 |
| STR-14 | Phiên dài | — | 1) Chơi liên tục 2 giờ | Không đứng hình, không rớt kết nối, độ trễ không tăng dần | P2 |
| STR-15 | Băng thông thấp | Giới hạn mạng người thuê còn 5 Mbps | 1) Stream một game | Chất lượng giảm nhưng vẫn chơi được | P3 |

## 3. Vòng đời phiên (session)

| ID | Test case | Điều kiện trước | Các bước | Kết quả mong đợi | Ưu tiên |
|---|---|---|---|---|---|
| SES-01 | Bắt đầu phiên sạch | Người thuê trước đã kết thúc phiên | 1) Người thuê B mở Desktop | Không còn file, icon, ứng dụng đang mở hay lịch sử trình duyệt của người thuê A | P1 |
| SES-02 | Thoát game thì đóng stream | Game đang chạy | 1) Thoát game từ menu của game | Stream tự đóng hoặc quay về danh sách ứng dụng | P1 |
| SES-03 | Kết thúc phiên từ portal | Người thuê đang stream | 1) Bấm Kết thúc phiên (End session) | Stream ngắt; người thuê không vào lại được phiên đó | P1 |
| SES-04 | Xóa đăng nhập game (Garena) | Người thuê A đã đăng nhập Garena rồi kết thúc phiên | 1) Người thuê B mở Garena | Không đăng nhập sẵn tài khoản của A; hiện màn hình đăng nhập | P1 |
| SES-05 | Xóa đăng nhập game (Steam và các launcher khác) | Như SES-04, áp dụng cho Steam, HoYoPlay, LevelUp | 1) Người thuê B mở từng launcher | Không còn tài khoản của người thuê trước | P1 |
| SES-06 | Máy sẵn sàng trở lại (non-vendor) | Phiên đã kết thúc | 1) Theo dõi portal | Máy sẵn sàng trở lại trong thời gian dự kiến (sau khi kiểm tra cập nhật và khởi động lại nếu có) | P1 |
| SES-07 | Máy vendor sau phiên | Phiên trên máy vendor đã kết thúc, cập nhật thành công | 1) Theo dõi portal 2) Thuê lại | Máy tắt và hiển thị offline/ngủ; sau khi được bật theo yêu cầu (on-demand), thuê và stream bình thường | P1 |
| SES-08 | Không thuê được khi đang cập nhật | Phiên vừa kết thúc | 1) Thử thuê ngay lập tức | Máy không được mở cho thuê trong lúc cập nhật (trạng thái `updating`) | P1 |
| SES-09 | Đăng xuất Windows trong stream | Đang stream Desktop | 1) Start → Sign out | Đúng hành vi đã thống nhất (phiên kết thúc gọn gàng hoặc bị chặn đăng xuất); máy không bị treo | P2 |
| SES-10 | Hết thời gian thuê | Thời gian thuê ngắn | 1) Để hết giờ | Có cảnh báo (nếu portal hỗ trợ), sau đó phiên kết thúc và máy được dọn sạch | P2 |
| SES-11 | Máy sập giữa phiên | Operator ngắt điện trong lúc stream | 1) Người thuê chờ 2) Operator bật máy | Người thuê thấy rõ bị ngắt kết nối; sau khi khởi động, máy sạch và sẵn sàng trở lại | P2 |

## 4. Trạng thái và heartbeat (tình trạng sẵn sàng trên portal)

| ID | Test case | Điều kiện trước | Các bước | Kết quả mong đợi | Ưu tiên |
|---|---|---|---|---|---|
| STA-01 | Máy khỏe hiển thị sẵn sàng | Flag `online` | 1) Xem portal | Sẵn sàng; trạng thái cập nhật trong chu kỳ heartbeat | P1 |
| STA-02 | Máy đang cập nhật bị ẩn | Flag `updating` (đang cập nhật) | 1) Xem portal | Không thuê được; hiển thị bảo trì hoặc bận | P1 |
| STA-03 | Máy `update_fail` bị ẩn | Flag `update_fail` | 1) Xem portal | Không thuê được | P1 |
| STA-04 | Máy `error` bị ẩn rồi trở lại | Operator dừng moonlight-web và chặn việc sửa | 1) Xem portal 2) Operator bỏ chặn | Không thuê được khi đang `error`; sẵn sàng trở lại sau khi sửa thành công (`online`) | P1 |
| STA-05 | Máy tắt nguồn | Operator tắt máy | 1) Xem portal sau vài phút | Hiển thị offline; không thuê được | P1 |
| STA-06 | Trạng thái ổn định trong phiên | Người thuê đã stream 30 phút | 1) Theo dõi portal bằng tài khoản thứ hai | Máy vẫn ở trạng thái đang được dùng; không mở cho người khác thuê | P2 |

## 5. Cập nhật (`checking-update`)

| ID | Test case | Điều kiện trước | Các bước | Kết quả mong đợi | Ưu tiên |
|---|---|---|---|---|---|
| UPD-01 | Không có bản cập nhật | Phiên bản đã mới nhất | 1) Người thuê A kết thúc phiên 2) Người thuê B thuê | Máy sẵn sàng trở lại; người thuê B stream bình thường | P1 |
| UPD-02 | Có bản cập nhật | Đã phát hành phiên bản Sunshine hoặc Moonlight mới | 1) Kết thúc phiên 2) Chờ 3) Thuê lại | Máy sẵn sàng trở lại; đăng nhập, danh sách ứng dụng và stream đều chạy; không hỏi PIN hay pairing | P1 |
| UPD-03 | Không cập nhật trong lúc đang thuê | Người thuê đang stream | 1) Chơi 30 phút | Stream không bị cập nhật làm gián đoạn; cập nhật chỉ chạy sau khi phiên kết thúc | P1 |
| UPD-04 | Cập nhật thất bại | Operator chặn tải từ GitHub | 1) Kết thúc phiên 2) Xem portal | Máy ở trạng thái `update_fail`, không thuê được; máy **không** tắt | P1 |
| UPD-05 | Pairing thất bại khi cập nhật | Operator làm pairing thất bại | 1) Kết thúc phiên 2) Xem portal | `update_fail`, không thuê được, không tắt máy. Khi auto-repair sửa xong pairing: máy non-vendor sẵn sàng trở lại; máy vendor tắt | P1 |
| UPD-06 | Máy vendor cập nhật thành công | Máy vendor | 1) Kết thúc phiên | Máy tắt (`onDemandGPUHost`); sau khi bật theo yêu cầu, người thuê stream bình thường | P1 |
| UPD-07 | Danh sách game sau cập nhật | UPD-02 | 1) Mở danh sách ứng dụng | Danh sách game giống trước khi cập nhật | P2 |
| UPD-08 | Nhiều chu kỳ cập nhật liên tiếp | — | 1) Lặp lại kết thúc phiên + thuê lại 5 lần | Mỗi lần đều sẵn sàng và stream được; không xuống cấp dần | P2 |

## 6. Auto-repair (giả lập lỗi)

| ID | Test case | Điều kiện trước | Các bước | Kết quả mong đợi | Ưu tiên |
|---|---|---|---|---|---|
| REP-01 | moonlight-web bị dừng khi máy rảnh | Operator: `net stop moonlight-web` | 1) Mở URL ngay 2) Thử lại sau 1–2 phút | Lúc đầu không vào được; trong khoảng 2 phút thì vào được. Portal hiện không thuê được trong chốc lát, rồi sẵn sàng | P1 |
| REP-02 | moonlight-web bị tắt khi đang stream | Người thuê đang stream; operator tắt moonlight-web | 1) Quan sát stream 2) Kết nối lại sau 2 phút | Stream rớt; kết nối lại được mà không cần operator | P1 |
| REP-03 | Sunshine bị tắt khi đang stream | Operator tắt `sunshine.exe` | Như REP-02 | Kết nối lại được trong vài phút; danh sách game vẫn còn | P1 |
| REP-04 | cloudflared bị dừng | Operator: `net stop cloudflared` | 1) Mở URL 2) Thử lại sau 1 phút | URL tạm mất, sau đó tự hoạt động lại không cần operator | P1 |
| REP-05 | cloudflared không khởi động lại được | Operator vô hiệu hóa service cloudflared | 1) Xem portal | Máy ở trạng thái `error`, không thuê được; giữ nguyên cho đến khi được sửa | P1 |
| REP-06 | Mất dữ liệu pairing | Operator xóa `pair_info` trong `moonlight-web\server\data.json` | 1) Đăng nhập 2) Chờ 2–4 phút 3) Thử lại | Lần đầu thất bại hoặc host hiện chưa pair; sau đó tự pair lại và stream được, người thuê không phải làm gì | P1 |
| REP-07 | Mất thông tin đăng nhập Sunshine | Operator xóa thông tin đăng nhập Sunshine | 1) Chờ 2) Stream | Stream được sau khi hệ thống tự khôi phục | P2 |
| REP-08 | `update_fail` + lỗi, máy non-vendor | Flag `update_fail`; operator dừng moonlight-web | 1) Chờ 2) Xem portal | Sau khi sửa, máy sẵn sàng trở lại (`online`) | P1 |
| REP-09 | `update_fail` + lỗi, máy vendor | Như trên, trên máy vendor | 1) Chờ | Sau khi sửa, máy tắt và hiển thị offline; trạng thái không bị chuyển về online | P1 |
| REP-10 | `update_fail` nhưng không có lỗi | Flag `update_fail`, mọi thứ bình thường | 1) Chờ 5 phút | Không có gì thay đổi: vẫn không thuê được, không tắt máy | P2 |
| REP-11 | Sửa thất bại liên tục | Operator chặn tải bản sửa và dừng moonlight-web | 1) Theo dõi portal trong 10 phút | Giữ trạng thái `error`, không thuê được; trạng thái không nhảy qua lại | P1 |
| REP-12 | Lỗi xảy ra trong lúc cập nhật | Đang cập nhật; operator dừng moonlight-web | 1) Theo dõi portal | Trạng thái giữ `updating`; auto-repair không can thiệp; cập nhật hoàn tất bình thường | P2 |

## 7. Độ ổn định của pairing

| ID | Test case | Điều kiện trước | Các bước | Kết quả mong đợi | Ưu tiên |
|---|---|---|---|---|---|
| PAI-01 | Người thuê không bao giờ thấy pairing | Bất kỳ trạng thái máy nào | 1) Đăng nhập và xem host | Không bao giờ hiện hộp thoại PIN, màn hình pairing hay biểu tượng khóa | P1 |
| PAI-02 | Người thuê đầu tiên sau khởi động nguội | Operator khởi động lại máy | 1) Thuê ngay khi máy sẵn sàng | Stream được ngay lần đầu | P1 |
| PAI-03 | Sunshine khởi động chậm | Operator làm Sunshine khởi động chậm | 1) Chạy cập nhật (kết thúc phiên) 2) Thuê | Pairing hoàn tất; stream được | P2 |
| PAI-04 | Cả 3 vòng pairing đều thất bại | Operator chặn cổng Sunshine 47990 | 1) Kết thúc phiên 2) Xem portal | Sau khoảng 3 phút, máy ở trạng thái `update_fail` và không thuê được | P1 |
| PAI-05 | Pairing sau cập nhật | Đã xong UPD-02 | 1) Thuê | Host đã pair; không có thiết bị trùng lặp hay lỗi | P1 |

## 8. Lưu trữ người dùng (ổ `U:`)

| ID | Test case | Điều kiện trước | Các bước | Kết quả mong đợi | Ưu tiên |
|---|---|---|---|---|---|
| STO-01 | Ổ `U:` xuất hiện | Đã cấu hình lưu trữ | 1) Mở Desktop 2) Chờ khoảng 30 giây 3) Mở File Explorer | Có ổ `U:`, nhãn "{Tên người thuê}'s Storage" | P1 |
| STO-02 | File được giữ lại | STO-01 | 1) Lưu một file vào `U:` 2) Kết thúc phiên 3) Thuê lại (cùng máy hoặc máy khác) | File vẫn còn | P1 |
| STO-03 | Tách biệt giữa người thuê | Người thuê A có file trên `U:` | 1) Người thuê B thuê và mở `U:` | B chỉ thấy dữ liệu của mình, không thấy file của A | P1 |
| STO-04 | File dung lượng lớn | STO-01 | 1) Chép file 1–5 GB vào `U:` | Chép xong; file không bị hỏng | P2 |
| STO-05 | File ngoài `U:` bị xóa | — | 1) Lưu file ra Desktop và Downloads 2) Kết thúc phiên 3) Thuê lại | Các file đó đã bị xóa; chỉ còn dữ liệu trên `U:` | P1 |
| STO-06 | Lưu trữ không khả dụng | Operator làm hỏng thông tin đăng nhập lưu trữ | 1) Mở Desktop | Vẫn chơi game được; không có `U:`; không crash hay bật hàng loạt thông báo lỗi | P2 |
| STO-07 | Kết thúc phiên khi đang chép file | Đang chép file | 1) Kết thúc phiên giữa chừng 2) Thuê lại | Không có file hỏng dở dang (hoặc trạng thái dở dang rõ ràng); `U:` vẫn hoạt động | P2 |
| STO-08 | Mở ứng dụng lần hai | Đã mở Desktop, sau đó mở một game | 1) Kiểm tra `U:` | Vẫn được mount; không bị mount hai lần | P3 |

## 9. Game và launcher

| ID | Test case | Điều kiện trước | Các bước | Kết quả mong đợi | Ưu tiên |
|---|---|---|---|---|---|
| GAM-01 | Mọi game trong danh sách đều mở được | — | 1) Lần lượt mở từng ứng dụng trong danh sách | Ứng dụng nào cũng mở được; không có lỗi "không tìm thấy file" hay shortcut hỏng | P1 |
| GAM-02 | Steam với tài khoản người thuê | — | 1) Mở một game Steam 2) Đăng nhập bằng tài khoản riêng của người thuê | Đăng nhập được; game chạy | P1 |
| GAM-03 | Game Garena | — | 1) Mở game 2) Đăng nhập | Hoạt động; lỗi Garena helper không chặn game | P1 |
| GAM-04 | HoYoPlay và LevelUp | — | 1) Mở từng launcher | Mở được; người thuê đăng nhập và chơi được | P2 |
| GAM-05 | Game cần quyền admin | Một game dùng bypass/chạy quyền cao | 1) Mở game | Chạy được mà không hiện hộp thoại UAC đòi mật khẩu | P1 |
| GAM-06 | Game cần cập nhật | Launcher báo có bản cập nhật | 1) Mở game | Cập nhật chạy được hoặc game đã mới nhất; người thuê không bị chặn vì thiếu quyền admin | P2 |
| GAM-07 | Mở game thứ hai | Game 1 đang chạy | 1) Mở game 2 từ danh sách ứng dụng | Hành vi rõ ràng (chuyển game hoặc từ chối); stream không bị đứng | P3 |
| GAM-08 | Người thuê tự tắt launcher | Steam đang mở | 1) Thoát Steam hoàn toàn | Stream đóng hoặc quay về đúng cách; lần mở sau vẫn chạy | P3 |

## 10. Bảo mật và giới hạn quyền

| ID | Test case | Điều kiện trước | Các bước | Kết quả mong đợi | Ưu tiên |
|---|---|---|---|---|---|
| SEC-01 | Không tắt máy / khởi động lại / đăng xuất | Desktop hoặc màn hình khóa | 1) Start → Power 2) Power trên lock screen 3) Sign out trên Start/CAD 4) `shutdown /s` | Không tắt/restart/sign-out được; máy vẫn chạy và session vẫn đăng nhập | P1 |
| SEC-02 | Không truy cập được script và bí mật | Đang stream Desktop | 1) Mở thư mục corescripts, `domain.txt`, `%ProgramData%\nextGPU\secrets`, `logs` | Bị từ chối truy cập hoặc không thấy | P1 |
| SEC-03 | Không mở được công cụ quản trị | — | 1) Mở Services, Task Scheduler, regedit, Computer Management, Device Manager | Bị chặn hoặc đòi thông tin admin mà người thuê không có | P1 |
| SEC-04 | Không dừng được dịch vụ stream | — | 1) `taskkill /im sunshine.exe /f` 2) `sc stop cloudflared` | Bị từ chối; nếu chạy được thì auto-repair tự khôi phục (REP-03) | P1 |
| SEC-05 | Không vào được giao diện quản trị Sunshine | — | 1) Mở `https://localhost:47990` trong stream | Đòi đăng nhập; người thuê không có thông tin | P1 |
| SEC-06 | Không xem được hồ sơ người dùng khác | — | 1) Mở `C:\Users\NextGPU-Authority` | Bị từ chối truy cập | P1 |
| SEC-07 | Không thay đổi được tài khoản | — | 1) Thử đổi mật khẩu `nextGPU` hoặc tạo người dùng mới | Bị từ chối | P2 |
| SEC-08 | Không lưu lại được gì sau phiên | — | 1) Thêm mục khởi động / shortcut vào thư mục Startup 2) Để một ứng dụng portable ngoài Desktop 3) Kết thúc phiên 4) Thuê lại | Tất cả đã bị xóa | P2 |
| SEC-09 | Không truy cập được máy khác | Có hai máy | 1) Sửa URL hoặc host ID sang máy khác | Không truy cập được hoặc bị từ chối đăng nhập | P2 |

## 11. Desktop và hiển thị

| ID | Test case | Điều kiện trước | Các bước | Kết quả mong đợi | Ưu tiên |
|---|---|---|---|---|---|
| DSP-01 | Hình nền ở mọi độ phân giải | — | 1) Stream ở 720p, 1080p, 4K | Hình nền hiển thị đầy đủ (Fit), không bị cắt hay kéo giãn; không có icon thừa | P2 |
| DSP-02 | Chỉ stream màn hình ảo | Có gắn màn hình vật lý | 1) Mở Desktop | Stream đúng màn hình, không phải màn hình phụ màu đen | P1 |
| DSP-03 | Đổi độ phân giải giữa các phiên | — | 1) Stream ở 1080p 2) Kết nối lại ở 1440p | Màn hình theo đúng thiết lập mới | P2 |
| DSP-04 | Thiết bị âm thanh | — | 1) Mở cài đặt âm thanh trong stream | Đầu ra âm thanh ảo được chọn và hoạt động | P2 |
| DSP-05 | Khóa màn hình khi không dùng | — | 1) Để stream không thao tác 20 phút | Màn hình không khóa người thuê ở ngoài, hoặc người thuê mở khóa được | P2 |
| DSP-06 | Hiển thị sau khởi động nguội | Operator đã khởi động lại máy | 1) Stream lần đầu sau khi khởi động | Không màn hình đen; đúng độ phân giải | P1 |

## 12. Khả năng chịu lỗi

| ID | Test case | Điều kiện trước | Các bước | Kết quả mong đợi | Ưu tiên |
|---|---|---|---|---|---|
| RES-01 | Khởi động lại khi máy rảnh | Operator khởi động lại máy | 1) Chờ 2) Thuê | Tự sẵn sàng trở lại; stream lần đầu hoạt động | P1 |
| RES-02 | Máy mất internet 2 phút | Operator rút dây mạng | 1) Theo dõi stream và portal 2) Có mạng lại | Stream rớt và máy hiển thị offline; máy tự trở lại và kết nối lại được | P1 |
| RES-03 | API AWS không hoạt động | Operator chặn endpoint AWS | 1) Tiếp tục stream | Stream hiện tại vẫn chạy bình thường | P2 |
| RES-04 | Mất điện khi đang cập nhật | Operator ngắt điện giữa lúc cập nhật | 1) Bật máy 2) Xem portal | Không bao giờ hiển thị sẵn sàng khi máy đang lỗi; máy tự phục hồi hoặc hiển thị `update_fail` / `error` | P1 |
| RES-05 | Sai múi giờ hoặc sai giờ hệ thống | Operator đặt UTC-7 (trường hợp NEXTGPU-103) | 1) Chạy phiên, kết thúc, thuê lại | Cập nhật, pairing và stream vẫn hoạt động | P2 |
| RES-06 | Cloudflare gặp sự cố | Operator chặn Cloudflare | 1) Mở URL | Trang lỗi rõ ràng; hoạt động lại khi Cloudflare phục hồi | P3 |
| RES-07 | Ổ hệ thống gần đầy | Operator làm đầy ổ `C:` | 1) Stream và mở game | Hành vi rõ ràng; máy không vẫn hiển thị sẵn sàng trong khi đã hỏng ngầm | P3 |

## 13. Bảo trì và gỡ cài đặt (ảnh hưởng người thuê thấy được)

| ID | Test case | Điều kiện trước | Các bước | Kết quả mong đợi | Ưu tiên |
|---|---|---|---|---|---|
| MNT-01 | Thêm game mới | Operator cài game, làm mới danh sách và đẩy lên AWS | 1) Xem portal và danh sách ứng dụng | Game mới xuất hiện ở cả hai nơi và mở được | P2 |
| MNT-02 | Gỡ game | Operator gỡ một game và làm mới danh sách | 1) Xem danh sách | Game đã biến mất; không còn mục hỏng | P2 |
| MNT-03 | Máy đang bảo trì | Operator chạy chkdsk hoặc công cụ chia ổ (các công cụ này khởi động lại máy) | 1) Xem portal | Không thuê được khi đang bảo trì; sẵn sàng trở lại sau đó | P2 |
| MNT-04 | Máy đã gỡ cài đặt | Operator chạy `uninstall-all.bat` | 1) Xem portal 2) Mở URL cũ | Không còn thuê được; URL không dẫn đến host bị lỗi | P2 |
| MNT-05 | Cài lại sau khi gỡ | Operator đăng ký lại máy | Lặp lại REG-01 đến REG-03 | Hoạt động như máy mới | P3 |

---

## Các điểm còn mở

- Kết quả mong đợi phụ thuộc vào portal người thuê (không nằm trong repo này) cần xác nhận với team portal: cách hiển thị `updating`, `update_fail` và `error` (SES-08, STA-02 đến STA-04), giới hạn thời gian thuê (SES-10), hành vi khi đăng xuất Windows (SES-09).
- Script EndSession không nằm trong repo này; cần đối chiếu thời gian khởi động lại/dọn dẹp ở SES-06 và SES-07 với script đó.

## Thứ tự chạy đề xuất

1. Toàn bộ case P1 trên máy non-vendor.
2. Toàn bộ case P1 trên máy vendor.
3. Các case P2.
4. Chạy lại bộ P1 sau một lần khởi động nguội (hiển thị, pairing và ổ `U:` nhạy cảm nhất với thứ tự khởi động).
