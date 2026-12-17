# Application control trên host thuê (AppLocker / WDAC)

> **Canonical decisions:** see **[SECURITY-HARDENING-DECISIONS.md](SECURITY-HARDENING-DECISIONS.md)** (2026-11-26).  
> That doc wins if anything here conflicts (e.g. MI/Steam, phase order, session AppID).

| Field | Value |
| ----- | ----- |
| **Audience** | Engineering / ops rental GPU |
| **Related** | [SECURITY-AUDIT.md](SECURITY-AUDIT.md), [SECURITY-HARDENING-DECISIONS.md](SECURITY-HARDENING-DECISIONS.md), rental ACL (`NextGPURestricted`), pipe elevate (F-01–F-03) |
| **Status** | Background / earlier draft — superseded for decisions by SECURITY-HARDENING-DECISIONS.md |
| **Date** | 2026-11-25 |

---

## 1. Mục tiêu

Giới hạn **app nào renter (`nextGPU`) được chạy**, giảm fake app / malware từ Desktop–Downloads, **không phá**:

- Steam / game update do **user bấm Update trên stream**
- Steam (và app `@ADMIN`) chạy **NextGPU-Admin**
- Playnite / NextGPU.Launcher elevate path

**Phase 1 (ưu tiên):** quản app (allow path/publisher).  
**Phase 2 (sau):** chặn shell (`cmd`, PowerShell, …) — không gộp vào phase 1.

---

## 2. Hiện trạng (corescript hôm nay)

| Control | Có? | Ghi chú |
| ------- | --- | ------- |
| ACL ổ data: Users RX + `NextGPURestricted` deny delete | Có | Renter khó xóa/ghi lung tung trên library |
| Deny `nextGPU` đọc `admincred.dat` | Có | |
| Pipe elevate: allowlist / helpers (F-01–F-03) | Có (sau hotfix) | Không còn `Exe` tùy ý → Admin |
| **AppLocker** allow/deny app theo group | **Chưa** | Renter vẫn chạy hầu hết EXE mình tạo/tải được (nếu ghi được chỗ đó) |
| **WDAC** Code Integrity | **Chưa** | Không có hàng rào kernel “chỉ mã được duyệt” |
| Chặn `cmd` / PowerShell cho renter | **Chưa** | |

**Hệ quả hôm nay:** isolation chủ yếu là **ổ đĩa + credential + pipe**. Session stream vẫn có thể chạy nhiều binary từ chỗ user ghi được (profile, một số Temp, v.v. tùy ACL cụ thể trên host).

```text
Hiện tại (rút gọn)

  nextGPU session
       │
       ├─► chạy EXE/script ở chỗ ghi được?  → thường CÓ (trừ chỗ ACL chặn)
       ├─► ghi Steam library?               → KHÔNG (RX) trừ khi process Admin
       ├─► pipe elevate arbitrary exe?      → KHÔNG (sau F-01)
       └─► đọc admincred?                   → KHÔNG
```

---

## 3. Đề xuất (khác gì hiện tại)

### 3.1 Phân lớp

| Layer | Công cụ | Việc |
| ----- | ------- | ---- |
| A | **AppLocker** (Audit → Enforce) | Allow app theo **path / publisher**; không allow chạy EXE từ profile/Downloads/Desktop/Temp của renter |
| B | **WDAC** (Audit trước, Enforce sau) | Kernel: máy chỉ chạy mã được policy chấp nhận (path/publisher/hash hẹp); siết DLL; vẫn giữ khi process đã elevate Admin |
| C | ACL rental (giữ) | Game/Steam/Playnite roots: renter RX; chỉ Admin/SYSTEM ghi |
| D | Pipe allowlist (giữ) | Elevate chỉ AppID / match allowlist / elevated-helpers |

**Hash:** chỉ tool nội bộ ít đổi (ví dụ `NextGPU.Launcher`). **Không** hash từng game (update Steam đổi hash → gãy liên tục).  
**Managed Installer:** không dựa cho Steam self-update (file sau update mất tag MI).  
**Không** tin theo tên file (`Steam.exe` ở đâu cũng được).

### 3.2 Giả định vận hành đã chốt

- **Steam luôn chạy NextGPU-Admin** (`@ADMIN` / elevate).
- **Update do user** bấm trên stream client (Steam/Epic/…), không bắt buộc maintenance window cho mọi patch.
- Process Admin ghi vào library đã path-allow → update in-place **không** cần sửa policy mỗi lần.

### 3.3 So sánh nhanh

| Khía cạnh | Hiện tại | Sau AppLocker (+ WDAC sau) |
| --------- | -------- | -------------------------- |
| Chạy EXE từ Downloads / Desktop | Thường được (nếu ghi được) | **Chặn** (không allow path đó) |
| Fake app đổi tên `Steam.exe` ngoài library | Có thể chạy nếu user chạy được file | **Chặn** nếu ngoài path/publisher allow |
| Steam Update in library (Admin) | OK với ACL | OK nếu path library nằm trong allow |
| Installer stub từ `%TEMP%` as Admin | OK | Có thể **WDAC chặn** → cần Audit + publisher/path hẹp, hoặc preinstall launcher |
| Pipe → Admin tùy ý | Đã harden | Giữ harden |
| cmd / PowerShell | Được | Phase 2 mới deny |

```text
Đề xuất (rút gọn)

  nextGPU (limited)
       │
       ├─► EXE trong path allow (hiếm khi renter tự ghi được) → tùy rule
       ├─► EXE từ Downloads/Desktop/Temp     → BLOCK (AppLocker / WDAC)
       └─► pipe elevate arbitrary            → BLOCK (F-01)

  Steam / game (@ADMIN = NextGPU-Admin)
       │
       ├─► ghi library (ACL Admin)           → OK
       ├─► binary mới trong path allow       → OK (WDAC/AppLocker path)
       └─► vẫn bị WDAC nếu chạy stub ngoài path/publisher
```

---

## 4. Update & installer (user-driven)

### 4.1 Steam luôn Admin + user bấm Update

1. Renter bấm Update trên stream.  
2. Steam (NextGPU-Admin) ghi vào Steam library.  
3. ACL cho phép Admin; path allow bao library → **policy không cần đổi**.

### 4.2 Case kiểu GTA / cần installer

- **Elevate Admin** vượt ACL ghi — **đủ cho quyền file**.  
- **WDAC** vẫn có thể chặn nếu setup chạy từ Downloads/Temp.  
- Ưu tiên: preinstall Rockstar/Steam game vào path allow; hoặc publisher allow nhà phát hành; Audit Temp trước khi Enforce WDAC.  
- Không mở “allow mọi Temp” chỉ để dễ cài.

### 4.3 Hash vs update (tóm Microsoft-aligned)

| Rule | Sau update binary |
| ---- | ----------------- |
| Path (root đã ACL) | Thường **vẫn chạy** |
| Publisher (cùng cert, version and above) | Thường **vẫn chạy** |
| Hash | **Block** đến khi ops đổi rule |
| Managed Installer + self-update | Dễ **mất trust tag** → không dùng cho Steam |

---

## 5. Nếu renter bằng cách nào đó vẫn chạy được script / EXE?

App control **giảm** bề mặt, không phải zero-risk. Bảng dưới = residual risk + lớp còn lại.

### 5.1 Kịch bản

| Cách renter có thể chạy mã | Phase 1 AppLocker | + WDAC Enforce | Lớp khác còn giữ |
| -------------------------- | ----------------- | -------------- | ---------------- |
| Tải `malware.exe` vào Downloads, double-click | **Block** (không allow path) | **Block** | — |
| Đổi tên thành `Steam.exe` nhưng để ngoài library | **Block** | **Block** | Không tin theo tên |
| Copy vào Steam library (nếu **ghi được** library) | Path allow có thể **cho chạy** | Có thể **cho chạy** | **ACL phải chặn write**; nếu ACL hỏng → đây là lỗ hổng chính |
| Macro / Office / browser exploit chạy code in-process | AppLocker EXE có thể không đủ | WDAC DLL/script tùy policy | Browser harden, patch |
| Lợi dụng game/overlay đã allow (code exec trong process game) | Đang chạy binary **đã allow** | Cùng | Process có thể là **Admin** nếu game `@ADMIN` → **nguy hiểm hơn** |
| Gọi pipe `launch-elevated` + exe lạ | Không liên quan AppLocker | Không liên quan | **F-01 deny** |
| Đọc `admincred.dat` / đổi Sunshine allowlist | — | — | ACL ProgramData / Sunshine config (F-06) |
| Phase 2 chưa có: mở `cmd` / `powershell` | Vẫn **được** (phase 1) | Tùy WDAC có allow `System32\cmd` không — thường OS allow | Phase 2 AppLocker deny shell cho renter group |
| Living-off-the-land: `mshta`, `wscript`, `rundll32` với payload | Phase 1 nếu chưa deny LOLBins → **rủi ro** | Siết script/LOLBin trong policy | Phase 2 mở rộng deny list |

### 5.2 Nếu chạy được rồi thì sao? (impact)

Giả sử bypass / policy chưa Enforce / ACL thủng:

1. **Chỉ as `nextGPU` (không Admin)**  
   - Phá session, đào coin, đánh cắp token stream, quấy library nếu ACL yếu.  
   - **Không** tự có password NextGPU-Admin nếu ACL cred đúng.  
   - Pipe không còn elevate tùy ý (F-01).  
   - Vẫn có thể phá trải nghiệm thuê / persistence user-level.

2. **Trong / qua process NextGPU-Admin** (game/Steam `@ADMIN` bị inject, hoặc plant vào chỗ Admin sẽ load)  
   - **Full local Admin** trên host → coi như mất máy (đổi policy, đọc secret Admin, tạo user, tắt WDAC nếu có quyền…).  
   - Đây là lý do ACL game root + không để renter write library **bắt buộc** đi cùng path allow.

3. **Script `.ps1` / `.bat`**  
   - Phase 1: nếu host association mở bằng `powershell`/`cmd` (system allow) → script có thể chạy interpreter hệ thống.  
   - Giảm rủi ro: Phase 2 deny shell/script host cho renter; WDAC script rules; ExecutionPolicy không đủ một mình.

### 5.3 Việc ops phải làm khi nghi bypass

1. Confirm ACL: `nextGPU` **không** Modify trên Steam library / Playnite / game roots.  
2. Confirm AppLocker/WDAC **Enforce** (không kẹt Audit).  
3. Event Viewer: AppLocker / CodeIntegrity — block hay allow.  
4. Pipe: thử elevate `cmd` as nextGPU → phải fail.  
5. `admincred.dat` / `elevated-helpers.json` / `resolved-appids.txt` — renter không write.  
6. Nếu process Admin bị chiếm → **rebuild gold image**, rotate creds, rotate CF/API tokens.

---

## 6. Việc AppLocker/WDAC **không** thay thế

- Pipe allowlist / helpers (F-01–F-03)  
- DPAPI + deny ACL admincred  
- Không để NextGPU-Admin trong `NextGPURestricted` (Steam update gãy)  
- Secrets plaintext (F-04), Moonlight default password (F-05), allowlist file tamper (F-06)

---

## 7. Rollout đề xuất

1. **AppLocker Audit** trên 1 máy gold (chơi Steam, Update, 2–3 game, Playnite elevate).  
2. Chỉnh path allow (Steam client, libraries, Playnite, `Program Files\NextGPU`, …).  
3. **AppLocker Enforce**.  
4. **WDAC Audit** → bổ sung publisher/path; xử lý Temp/installer nếu log báo block.  
5. **WDAC Enforce** khi inventory sạch.  
6. **Phase 2:** deny `cmd`, `powershell`, `pwsh`, `wscript`, `cscript`, `mshta`, … cho group renter (`NextGPURestricted`).

Nhóm policy: dùng **`NextGPURestricted`** (đã có trong corescript) hoặc đổi tên thống nhất — tránh tạo `NextGPU-Renters` song song nếu chưa migrate.

---

## 8. Checklist kiểm chứng

**As `nextGPU`**

- [ ] EXE từ Desktop/Downloads → **blocked**  
- [ ] Fake tên `Steam.exe` ngoài library → **blocked**  
- [ ] Pipe elevate exe lạ → **denied**  
- [ ] `cmd` / PowerShell → vẫn mở được ở phase 1; phase 2 thì blocked  

**Steam / game (Admin)**

- [ ] Launch Steam elevated → OK  
- [ ] User bấm Update trên stream → OK  
- [ ] Chơi 1 game lớn → OK  

**ACL**

- [ ] `nextGPU` không ghi được Steam library  
- [ ] NextGPU-Admin **không** member `NextGPURestricted`  

---

## 9. Tóm tắt một đoạn

Hiện tại host dựa ACL + pipe harden, **chưa** AppLocker/WDAC — renter vẫn dễ chạy binary từ chỗ ghi được. Đề xuất thêm AppLocker (rồi WDAC): allow theo path/publisher trên thư mục đã khóa write, Steam luôn Admin nên user Update trên stream vẫn được; hash chỉ cho tool nội bộ. Nếu renter vẫn chạy được mã (bypass, Audit-only, ACL thủng, LOLBin, inject vào process Admin), impact nhẹ nhất là phá session; **nặng nhất là Admin qua game/Steam elevated** — vì vậy path allow **bắt buộc** kèm ACL chặt và không coi App Control là đủ một mình.
