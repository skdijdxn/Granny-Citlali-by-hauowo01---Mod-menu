# Citlali gameplay scale fix — 2026-11-16

Đã sửa trực tiếp `F:/Granny/BepInEx/plugins/CitlaliMod/CitlaliMod.dll`.

## Nguyên nhân và cách sửa

Menu và gameplay dùng kích thước thế giới khác nhau. Log gốc ghi chiều cao
Granny là khoảng 1,28 ở menu và 4,84 ở gameplay. Tuy nhiên, mã
`MatchGrannyHeight` chỉ chấp nhận `1.1 < height < 2.0`; gameplay rơi về
`TargetHeight = 1.28`. Citlali vì thế chỉ cao khoảng 1,05 trong cả hai cảnh.

Đã đổi giới hạn trên từ 2 thành 20 đơn vị thế giới. Vẫn giữ giới hạn dưới,
fallback cho bounds lỗi, `MatchGrannyHeight = true` và `ScaleMultiplier = 0.82`.
Menu giữ kích thước cũ; gameplay giữ cùng tỷ lệ Citlali/Granny là 82%.
Đây là tỷ lệ model với cảnh, không phải số pixel trên màn hình vì camera khác nhau.

Không có mã nguồn C# trong thư mục game nên bản sửa dùng Mono.Cecil có sẵn
trong BepInEx. So sánh toàn bộ IL của các phương thức cấp cao nhất xác nhận
chỉ đổi một hằng số trong constructor và một chuỗi mô tả cấu hình;
xem `il-diff.txt`. Không đổi animation, mesh, vật liệu hoặc gameplay AI.

## Bằng chứng kiểm tra

Yêu cầu: vào gameplay, Citlali phải giữ tỷ lệ với môi trường giống menu.

`Test-Scale.ps1` lấy trực tiếp nhánh chọn chiều cao từ IL của DLL và chạy
bằng CLR DynamicMethod. Chỉ thay việc đọc bounds Unity và config BepInEx bằng
tham số đầu vào; các phép so sánh và nhánh rẽ dùng mã thực tế của DLL.

Trước sửa: 3 kiểm tra thất bại — gameplay lấy 1,28 thay vì 4,84; chiều cao
2 đơn vị bị loại; tỷ lệ menu/gameplay là 0,82/0,21686.
Sau sửa: cả 9 kiểm tra đều PASS, gồm menu, gameplay, 2 đơn vị, tắt matching,
zero, NaN, infinity, bounds quá lớn, và tỷ lệ bằng nhau.

Chạy kiểm tra lại từ PowerShell:

```powershell
& 'F:/Granny/ModFixes/CitlaliScale/Test-Scale.ps1'
```

Đã mở game, quan sát Citlali ở menu, bấm Play → Continue và vào gameplay.
Log chạy thực tế sau sửa:

| Cảnh | Chiều cao Citlali | World scale |
|---|---:|---:|
| Menu | 1,049 | 0,636 |
| Gameplay | 3,967 | 2,404 |

Xem `runtime-check.log`. Không có Error/Exception trong log lần kiểm tra.
Phiên game kiểm tra đã được đóng. Chưa gặp Citlali trực tiếp trong gameplay
để so ảnh; kích thước gameplay đã được xác nhận bằng log tạo model thực tế.
Không có bộ test/coverage của dự án hay source C#, nên không tuyên bố coverage
toàn bộ plugin. Không có Git repository và không tạo commit.

DLL sau đó đã được cập nhật vật liệu PrimoToon; hash của bản chỉ sửa scale
không còn đại diện cho DLL hiện tại. `Test-Scale.ps1` vẫn kiểm tra trực tiếp
nhánh scale trong DLL đang cài.

## Cập nhật ngày 2026-11-17

Đã xóa `original/`, `Restore-Original.ps1` và DLL vá trùng theo yêu cầu người
dùng. Không tạo thêm bản sao lưu. `F:/Granny Backup/` của người dùng không bị
thay đổi. `Apply-ScaleFix.ps1` là script lịch sử của lần vá đầu, không cần
chạy lại trên bản mod đã cài.

## Tự đánh giá kết quả

| Tiêu chí | Điểm / 5 | Bằng chứng và giới hạn |
|---|---:|---|
| Độ chính xác | 4 | 9 test PASS và log gameplay 3,967; chưa có ảnh NPC sau sửa trong gameplay. |
| Đầy đủ | 4 | Đã cài DLL và giữ menu; bản sao lưu phụ đã xóa theo yêu cầu; mới kiểm tra một cấu hình độ khó. |
| Rõ ràng | 4 | Ghi nguyên nhân, số đo và cách hoàn tác; chi tiết IL chủ yếu dành cho người sửa mod. |
| Dùng ngay | 5 | DLL đã nằm đúng thư mục plugin và đã nạp thành công trong game. |
| Ngắn gọn | 4 | Giữ giải thích trong tài liệu riêng; tài liệu có thêm bằng chứng kỹ thuật để tái kiểm tra. |

Trung bình: 4,2/5. Cải thiện có ích nhất là chụp Citlali trong gameplay tại
cùng cửa như ảnh gốc, rồi xác nhận thêm các độ khó nếu cần. Người dùng có thể
kiểm tra ngay khi mở game; đánh giá này phân biệt kết quả đo được và phần chưa
quan sát bằng hình ảnh.
