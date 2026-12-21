# Citlali shading / PrimoToon — 2026-11-17

Đã chỉnh bản mod trong `F:/Granny`, dựa trên shader trong
`F:/shader/unity/PrimoToon-main.zip`.

## Thay đổi

- Sửa chiều tam giác của 8 mesh sau phép đổi hệ tọa độ Blender → Unity.
  Trước đó pass outline vẽ đè lên mặt trước, che màu và texture gốc.
  `citlali_model.bin` chỉ thay thứ tự index; exporter cũng đã sửa để lần xuất
  sau giữ kết quả đúng.
- Sửa hướng bóng mặt theo trục Y của xương đầu `DEF-spine.006`, chuyển về
  object space trước khi gửi vào shader. Làm mềm ranh giới bóng mặt.
- Giảm độ rộng outline xuống `0.008`, giảm highlight tóc và phản xạ kim loại.
  Giữ các texture diffuse, lightmap, normal, ramp và vật liệu mắt riêng.
- Dựng lại `.festivity/PrimoToon`: sửa hướng đèn point/spot theo vị trí bề
  mặt, tránh chia cho 0 ở ramp, thống nhất day/night và xử lý hướng sáng rỗng.
- Chuyển RGB màu sang Linear để tính shading rồi trở lại Gamma của Granny;
  alpha và các map dữ liệu giữ nguyên. Giới hạn màu ánh sáng môi trường để
  đèn HDR ở menu không làm cháy trắng da/tóc. Sửa vị trí đèn phụ thứ tư.
- Bổ sung ForwardAdd và native AutoLight: đèn spotlight của menu, đèn point
  và directional tạo hướng sáng, nhận bóng và đổ bóng thật. Ánh sáng cộng
  thêm chỉ đóng góp phần sáng của vật liệu, không cộng lại màu nền.
- Sửa cảm giác nhìn xuyên ở gameplay bằng `CitlaliRenderCompatibility.dll`.
  SSAO cũ dùng G-buffer của cảnh phía sau cho Citlali chỉ có pass Forward.
  Plugin bật `forceForwardCompatibility` khi camera Deferred nhìn thấy
  Citlali, giữ AO và các thông số khác, khôi phục khi không còn cần thiết.
- Giữ bản sửa scale và hai file overlay `version.dll`, `citlali.dat`.

Shader và công cụ dựng nằm trong `UnityProject/`; hướng dẫn kỹ thuật trong
`UnityProject/LOCAL_CHANGES.md`. Giấy phép GPL-3.0 của PrimoToon được giữ tại
`UnityProject/Assets/PrimoToon/LICENSE`.
Nguồn gốc: https://github.com/festivities/PrimoToon.

## Kiểm tra

`Test-Winding.py` kiểm tra tam giác theo normal thật của model: cả 8 mesh PASS.
`Test-FaceBasis.py` đọc skeleton và IL của DLL đang cài: hướng đầu PASS.
`../CitlaliScale/Test-Scale.ps1` thực thi nhánh scale của DLL: 9/9 PASS.

GPU regression lấy trực tiếp helper shader để kiểm tra hướng đèn và màu.
Kết quả và xác thực bundle nằm trong `build/`. Builder nạp lại bundle và
kiểm tra đủ shader/variant collection; không chỉ dựa vào mã thoát của Unity.
5 kiểm tra hướng sáng và 11 kiểm tra màu GPU PASS, gồm texture RGBA32 sRGB
đúng cách plugin tạo ở runtime, alpha/data, đèn HDR và attenuation bằng 0.
Shader compiler không có warning/error trong kết quả dựng cuối.
Kiểm tra camera Forward/Deferred thật đều giữ opaque color và eye-depth.
Kiểm tra đèn native: spotlight trái/phải, point/directional, nhận bóng từ
vật che và đổ bóng lên Standard đều PASS (`build/regression-lighting.txt`).

Các script trên có thể chạy lại từ PowerShell/Python. `Apply-Materials.ps1`
áp dụng các hằng số vật liệu cho DLL đúng cấu trúc, khi game đã đóng.
Không tạo thêm bản sao lưu theo yêu cầu người dùng.
`Compile-Compatibility.ps1 -Install` dựng/cài plugin tương thích khi game
đã đóng. `RuntimeDiagnostics.cs` chỉ dùng thử; DLL chẩn đoán không được đặt
trong thư mục plugin sau khi hoàn thành.

## Xác nhận trong game

Đã mở game với bản cuối, quan sát menu: texture da/tóc/trang phục hiển thị,
không còn lớp outline phủ kín hoặc đèn menu làm cháy trắng. GIF và ảnh liên
kết vẫn hiển thị. Đã bấm Play → Continue, game tải cảnh gameplay.
`runtime-check.log` ghi shader `.festivity/PrimoToon`, `supported=True` và
dùng shader này ở cả menu/gameplay; không có Error/Exception trong lần chạy.
Chiều cao Citlali lần lượt là 1,049 và 3,967, giữ tỷ lệ đã sửa.
Đã tái hiện mảng tối hình chữ nhật trên váy với model thử được bake từ
Citlali thật trong phòng đầu gameplay. Khi plugin tự bật chế độ AO tương
thích, da/váy sạch vệt nền và bóng model vẫn hiện trên tường/sàn. Kiểm tra
này không bao phủ mọi phòng, độ khó và góc đèn. Log tương ứng:
`runtime-ao-before.log`, `runtime-ao-fixed.log`, `runtime-native-lighting.log`.
Lần chạy cuối không có công cụ thử: `runtime-final.log` ghi đúng 2 plugin
CitlaliMod/RenderCompatibility, shader supported, tự bật AO tương thích,
chiều cao 1,049/3,967 và không có Error/Exception. Overlay GIF/ảnh liên kết
vẫn hiển thị ở menu. Game đã đóng sau kiểm tra.

SHA256 bundle đang cài:
`2A5BAB524E48C652A35AF4AB1DEBFABD23A5C807CF2AB5BAF51B327080FD427D`.

SHA256 plugin tương thích:
`8EB0ECCBA1DD740C6CE17345D4D638ACD513BF0BA663E9EF0B32534E369296E1`.

## Tự đánh giá

Kết quả 4,4/5: đã cài sửa ánh sáng và SSAO, xác nhận runtime cùng kiểm tra GPU.

| Tiêu chí | Điểm / 5 | Bằng chứng / cải thiện |
|---|---:|---|
| Chính xác | 4 | GPU color/direction/depth/light/shadow PASS; runtime sạch vệt AO trong phòng thử, chưa bao phủ mọi cảnh. |
| Đầy đủ | 4 | Cả hướng sáng/bóng thật và lỗi vệt nền được xử lý; cần kiểm thử chơi dài hơn ở các phòng khác. |
| Rõ ràng | 5 | Phân biệt lỗi vật liệu với SSAO và ghi bằng chứng tái hiện trước/sau. |
| Dùng ngay | 5 | DLL, model và bundle đúng vị trí; game nạp shader thành công. |
| Ngắn gọn | 4 | Kết quả chính ngắn; tài liệu có thể rút thêm phần lịch sử thay đổi. |

Không có vấn đề mức 1–2. Cải thiện ưu tiên: kiểm thử chơi dài hơn ở nhiều
phòng/nguồn sáng. Tự kiểm: kết quả dùng được ngay và nêu rõ phạm vi đã thử.
