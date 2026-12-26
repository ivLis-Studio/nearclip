<p align="center">
  <a href="https://ivlis-studio.github.io/nearclip/?lang=ko">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="docs/readme/banner-ko-dark.png">
      <img src="docs/readme/banner-ko-light.png" width="880" alt="ivLis STUDIO의 Nearclip — 여기서 복사하고, 저기서 붙여넣기. Mac, Windows, Android, iPhone을 하나의 클립보드로.">
    </picture>
  </a>
</p>

<p align="center">
  <a href="https://github.com/ivLis-Studio/nearclip/releases/latest"><img alt="최신 릴리스" src="https://img.shields.io/github/v/release/ivLis-Studio/nearclip?style=flat-square&label=release&color=4C5BF5"></a>
  <a href="https://github.com/ivLis-Studio/nearclip/releases"><img alt="다운로드" src="https://img.shields.io/github/downloads/ivLis-Studio/nearclip/total?style=flat-square&label=downloads&color=1D1D1F&cacheSeconds=3600"></a>
  <img alt="macOS 14+" src="https://img.shields.io/badge/macOS-14%2B-1D1D1F?style=flat-square&logo=apple&logoColor=white">
  <img alt="Windows 10+" src="https://img.shields.io/badge/Windows-10%2B-1D1D1F?style=flat-square&logo=windows&logoColor=white">
  <img alt="Android 8+" src="https://img.shields.io/badge/Android-8%2B-1D1D1F?style=flat-square&logo=android&logoColor=white">
  <img alt="iOS 17+" src="https://img.shields.io/badge/iOS-17%2B-1D1D1F?style=flat-square&logo=apple&logoColor=white">
  <a href="LICENSE"><img alt="라이선스: MIT" src="https://img.shields.io/badge/license-MIT-1D1D1F?style=flat-square"></a>
</p>

<p align="center"><b>Mac·Windows·Android·iPhone 모두 무료</b> — 계정도, 서버도 없이 종단 간 암호화.</p>

<p align="center">
  <a href="https://apps.apple.com/app/id6826568136?platform=mac"><b>Mac App Store</b></a> ·
  <a href="https://apps.microsoft.com/detail/9PNQ3Z9S83QS"><b>Microsoft Store</b></a> ·
  <a href="https://play.google.com/store/apps/details?id=studio.ivlis.nearclip"><b>Google Play</b></a> ·
  <a href="https://apps.apple.com/app/id6826568136"><b>App Store</b></a> ·
  <a href="https://github.com/ivLis-Studio/nearclip/releases/latest"><b>직접 다운로드</b></a> ·
  <a href="https://ivlis-studio.github.io/nearclip/?lang=ko"><b>웹사이트</b></a> ·
  <a href="#설치">설치</a> ·
  <a href="#동작-방식">동작 방식</a> ·
  <a href="docs/PROTOCOL.md">프로토콜</a> ·
  <a href="README.md">English</a>
</p>

<!-- 영상은 GitHub 첨부 파일이라 여기서 바로 재생됩니다. 원본: promo/ -->
https://github.com/user-attachments/assets/3cb7e666-62b4-41c2-a739-2765a2fcd443

<p align="center"><sub>50초 · 소리를 켜고 보세요 · <a href="https://ivlis-studio.github.io/nearclip/?lang=ko#film">웹사이트에서 보기</a></sub></p>

## 1.10의 새로운 기능

기록 창이 **방금 복사한 것부터** 시작하고, 폴더는 위쪽 한 줄에 모였습니다. ⌃⌘V(Windows는 Win+Alt+V)를 누른 채 **V를 더
누르면** 다음 항목으로 가고, 손을 떼면 복사되거나 붙여넣어집니다. 휴대폰에서는 복사한 **계좌번호**에서 은행과 번호가 채워진 토스나
카카오페이를 바로 엽니다. 메뉴는 짧아졌고, Windows 설정에는 검색이 생겼습니다. 직접 내려받은 Mac과 Windows 버전은 버튼 하나로
**스스로 업데이트**합니다. [1.10 릴리스 노트](docs/releases/1.10.0.md)를 참고해주세요.

## 한 기기에서 복사하고, 다른 기기에서 붙여넣기

Nearclip은 Mac, Windows PC, Android 폰, iPhone과 iPad의 클립보드와 검색 가능한 기록을 하나로 묶어 줍니다.
Mac과 iPhone, 일부 Windows PC와 Android 폰끼리는 이미 클립보드를 나눠 쓰지만, Nearclip은 제조사와 상관없이
**모든 기기를 모든 기기와** 잇습니다.

같은 Wi‑Fi에서는 기기끼리 서로를 찾아 바로 통신합니다. **원격 연결**을 켜면 앱마다 내장된 Tailscale 노드를 통해
네트워크가 달라도 서로 닿습니다. **Nearclip 서버도, 계정도 없고**, 모든 내용은 내 기기만 가진 키로 **종단 간 암호화**됩니다.

<table>
  <tr>
    <td width="33%" valign="top"><img src="website/public/assets/media/pair-1-ko.webp" alt="Mac 메모에서 복사한 한 줄을 Windows PC 채팅창에 붙여넣는 모습"><br><b>Mac → Windows PC</b><br><sub>메모에서 복사한 한 줄을 PC 채팅창에 그대로.</sub></td>
    <td width="33%" valign="top"><img src="website/public/assets/media/pair-2-ko.webp" alt="Android 폰에 문자로 온 인증번호가 Windows PC 웹페이지의 칸에 들어가는 모습"><br><b>Android → Windows PC</b><br><sub>휴대폰에 문자로 온 인증번호가 클릭 한 번에 PC 입력란으로.</sub></td>
    <td width="33%" valign="top"><img src="website/public/assets/media/pair-3-ko.webp" alt="iPhone에서 보낸 한마디가 발표 중인 Windows PC 화면에 뜬 모습"><br><b>iPhone → Windows PC</b><br><sub>친구에게 보낼 말이 발표 화면에 떴다면? 바로 거두세요.</sub></td>
  </tr>
</table>

## 네이티브 앱 네 개

<table>
  <tr>
    <td align="center" valign="top" width="25%"><img src="website/public/assets/media/app-mac-ko.webp" height="260" alt="Mac 메뉴 막대 아래에 열린 Nearclip 기록 패널"><br><b>macOS</b><br><sub>메뉴 막대 앱 · <kbd>⌃⌘V</kbd>로 기록 패널 열기</sub></td>
    <td align="center" valign="top" width="25%"><img src="website/public/assets/media/app-win-ko.webp" height="260" alt="Windows 작업 표시줄 위에 열린 Nearclip 플라이아웃"><br><b>Windows</b><br><sub>알림 영역 앱 · <kbd>Win</kbd> <kbd>Alt</kbd> <kbd>V</kbd>로 플라이아웃 열기</sub></td>
    <td align="center" valign="top" width="25%"><img src="website/public/assets/media/app-android-ko.webp" height="260" alt="Android 폰의 Nearclip 기록 화면"><br><b>Android</b><br><sub>백그라운드에서 받기 · 타일, 공유, 텍스트 메뉴로 보내기</sub></td>
    <td align="center" valign="top" width="25%"><img src="website/public/assets/media/app-ios-ko.webp" height="260" alt="iPhone의 Nearclip 기록 화면"><br><b>iPhone &amp; iPad</b><br><sub>붙여넣기를 탭해 보내기 · 열자마자 밀린 내용 받기</sub></td>
  </tr>
</table>
<p align="center"><sub>네 앱의 같은 기록. 더 많은 화면은 <a href="#스크린샷">아래</a>에 있습니다.</sub></p>

| | macOS | Windows | Android | iOS / iPadOS |
|---|---|---|---|---|
| 만든 기술 | Swift · SwiftUI + AppKit | C# · WinUI 3 (Windows App SDK) | Kotlin · Jetpack Compose | Swift · SwiftUI |
| 보내기 | 복사하면 자동 | 복사하면 자동 | 앱, 빠른 설정 타일, 알림, 공유, 텍스트 선택 — 또는 Shizuku로 즉시 | 붙여넣기 버튼, 또는 앱을 열 때 자동 |
| 받기 | 자동 (+알림) | 자동 (+알림) | 백그라운드에서 자동 | 앱이 열려 있을 때 (+열면 밀린 내용) |
| 요구 사항 | macOS 14 | Windows 10 1809 | Android 8 | iOS 17 |
| 소스 | [apple/macOS](apple/macOS) | [windows/](windows) | [android/](android) | [apple/iOS](apple/iOS) |

Electron도, 웹뷰도 없습니다. 앱마다 그 플랫폼의 컨트롤, 글꼴, 아이콘을 씁니다.

## 기능

- 텍스트(최대 4MB), 링크, 색상, 이미지(최대 32MB, PNG 또는 JPEG) **실시간 동기화**
- **차례로 붙여넣기**: 컴퓨터에서 이름, 전화번호, 주소를 하나씩 복사한 다음 ⌘V나 Ctrl+V를 세 번 누르세요. 작은 카드가 다음
  차례를 보여 주고, 건너뛰거나 되돌아가거나 순서를 바꿀 수 있습니다. 여러 줄로 된 글이나 표의 칸을 나눠서 하나씩 붙여넣을 수도
  있습니다. 권한이 필요 없고, 입력하는 내용은 읽지 않습니다. **고정 항목 단축키**로는 자주 쓰는 문구를 어느 앱에나 붙여넣습니다.
- **복사한 파일도 바로 붙여넣기**: Finder나 파일 탐색기에서 파일이나 폴더를 복사하면 다른 컴퓨터에서 그대로 붙여넣을 수
  있습니다(한 번에 200MB까지). 휴대폰에서도 받을 수 있습니다. 받은 파일을 저장할 폴더와 묻지 않고 받을 크기를 Wi-Fi와 모바일
  데이터에서 따로 정합니다.
- **서식도 그대로**: 굵은 글씨, 링크, 표가 일반 텍스트와 함께 HTML·RTF로 전달됩니다.
- **큰 이미지도 바로 보입니다.** 이미지를 복사한 기기가 인코딩하기 전에 먼저 알려서, 다른 기기에 곧바로
  <em>iPhone에서 이미지 받는 중…</em>과 용량, 진행률 바가 뜹니다(컴퓨터는 알림, 휴대폰 앱은 카드, Android 백그라운드는 조용한
  배너). 다 받으면 같은 자리가 *iPhone에서 복사됨*으로 바뀝니다.
- 모든 기기에 **같은 기록**: 텍스트와 링크는 10,000개, 이미지는 1,000장까지 보관합니다. 검색, 종류·기기·날짜 필터, 크게 보기, 끌어다
  놓기, 모든 기기에서 삭제와 되돌리기를 모두 지원합니다. 컴퓨터에서 복사한 클립에는 앱 이름이 보이고, 링크에는 그 페이지의 제목과 사진을
  표시할 수 있습니다(기본 꺼짐). **고정한 항목과 문구**는 정리한 폴더까지 동기화됩니다. 문구를 복사할 때 오늘 날짜, 시간, 요일, 최근
  복사한 글이 저절로 채워집니다.
- **기억나는 대로 검색**: ‘전화번호’, ‘계좌번호’, ‘어제’, ‘지난주’라고 쓰면 그에 맞는 항목을 찾습니다. 계좌번호에 ‘월세’처럼 원하는
  말을 **키워드**로 달아 두면 모든 기기에서 그 말로도 찾습니다. 초성만 써도, 글자를 다 쓰기 전에도, 낱말 여러 개로도 찾습니다. 찾은
  항목에서 그 앞뒤로 복사한 것을 볼 수도 있습니다.
- **폴더 자동 정리**: ‘github.com 링크는 개발 폴더로’처럼 규칙을 정하면 복사한 것이 저절로 들어갑니다. 종류, 들어 있는 말, 복사한 앱과
  기기로 정하고, 규칙은 모든 기기에서 함께 씁니다.
- **팝업 또는 화면 아래**: 컴퓨터의 기록은 작은 창으로도, 화면 아래에 길게 펼친 카드로도 열립니다. 고른 항목은 복사하거나 쓰던 앱에
  바로 붙여넣고, ⌥나 Alt를 함께 누르면 그때만 반대로 합니다. 핀을 누르면 창이 닫히지 않아서 항목을 하나씩 눌러 문서에 넣을 수 있습니다.
  단축키를 누른 채 V를 더 눌러 항목을 고르고 손을 떼도 됩니다.
- **이미지 속 글자**: 캡처에 적힌 글자로 기록을 검색하고, 이미지에서 글자를 복사합니다. 글자는 내 기기 안에서 인식해
  (Apple 기기는 Vision, Windows는 Windows.Media.Ocr, Android는 Tesseract) 내 기기끼리만 결과를 나눕니다. 이미지 속 QR
  코드도 열거나 복사합니다. 아무것도 업로드하지 않습니다.
- **다른 기기에서 열기**: 링크를 다른 기기의 브라우저에 바로 띄우고, 컴퓨터에 있는 전화번호로 휴대폰에서 전화를 겁니다.
  Nearclip이 없는 휴대폰에는 텍스트와 링크를 QR 코드로 보여 주세요.
- **되돌리기와 거두기**: 다른 기기에서 온 복사가 내가 복사한 내용을 덮으면 한 번만 눌러 되돌립니다. 잘못 복사한 것은 한 시간 안에 모든
  기기에서 거둡니다. 다른 기기의 클립보드에서도 지워집니다.
- **기기별로 받을 내용**: 회사 PC에는 링크만, 근무 시간에만. 어느 기기에서든 한 번 정하면 모든 기기가 지킵니다.
- **백업**: 기록과 고정 항목을 비밀번호로 암호화한 파일 하나에 담고, 어느 기기에서든 복원합니다.
- **복사 그 이상**: 클립에서 바로 전화를 걸고, 메일을 쓰고, 지도를 열고, 캘린더에 추가합니다. 휴대폰에서는 계좌번호에서 토스나
  카카오페이를 은행과 번호가 채워진 채로 엽니다. 여러 클립을 골라 하나로
  복사하고, 서식이나 링크의 추적 정보를 빼거나 색상을 HEX, RGB, HSL로 바꿔 복사할 수 있습니다.
- **연결 확인**: 기기가 연결되지 않는 이유를 찾아 해결 버튼까지 보여 줍니다. 기기 목록에는 연결된 휴대폰과 노트북의
  배터리가 표시됩니다.
- **인증번호를 입력할 곳으로**: 문자(Android는 카카오톡도)로 4~8자리 인증번호가 오면 휴대폰이 번호만 다른 기기로 보내고,
  받은 기기는 “iPhone에서 인증번호가 도착했어요! 복사할까요?”라고 묻습니다. 컴퓨터에서는 *Safari에 입력*을 누르면 쓰던 앱에
  번호가 바로 들어갑니다. 휴대폰에서 누를 것도, 저절로 입력되는 것도 없습니다. Android는 메시지 알림을 읽고(기본 켜짐, Android 15
  이상은 Shizuku나 adb로 한 번 허용), iPhone은 단축어의 메시지 자동화가 *인증번호 보내기*를 실행합니다.
- **되돌아오는 복사 없음**: 같은 내용을 다시 복사해도 — 이미지를 두 번 넣는 캡처 도구, Nearclip이 넣은 내용을 되돌려 놓는
  Windows와 연결·유니버설 클립보드 — 다시 퍼지지 않습니다.
- **계정 없는 연결**: 휴대폰 카메라로 QR 코드를 찍으면 설치부터 연결까지 이어집니다. 컴퓨터끼리는 주변 기기에서 골라 두 화면의 6자리
  코드를 비교합니다. 연결된 기기라면 어느 기기에서든 새 기기를 추가할 수 있습니다.
- **메시 동기화**: 닿는 모든 기기끼리 연결하고 받은 클립을 전달하므로, 일부만 연결돼도 결국 모두 같아집니다. 꺼져 있던 기기는
  돌아오면 놓친 것을 모두 받고, 새 기기에서는 원하면 이전 기록을 모두 가져옵니다.
- **원격 연결**(선택): *다른 네트워크에서도 동기화*를 켜고 기기마다 같은 무료 Tailscale 계정으로 로그인하세요. 앱마다
  Tailscale 노드가 내장되어 있어 따로 설치할 것도, VPN 프로필도 없습니다. Wi‑Fi가 항상 우선이고, 기기마다 연결 방식
  (*연결됨 · 같은 네트워크* 또는 *연결됨 · 원격*)을 보여 줍니다.
- **블루투스로 가까이서 연결**(베타, 선택): 네트워크가 전혀 없어도 가까이 있는 기기와 텍스트, 인증번호, 작은 이미지를 주고받습니다. 나머지는
  네트워크에 다시 연결되면 따라옵니다.
- **개인정보 보호**: 비밀번호 관리자가 비공개로 표시한 항목은 동기화하지 않습니다(macOS `org.nspasteboard.ConcealedType`,
  Windows `ExcludeClipboardContentFromMonitorProcessing`, Android `EXTRA_IS_SENSITIVE`). 컴퓨터에선 앱을 제외할 수 있고,
  모든 기기에서 일시정지할 수 있습니다. 15분이나 1시간만 멈출 수도 있습니다. 복사한 사진은 촬영 위치를 지우고 보내며,
  화면 공유와 녹화에서 Nearclip을 숨길 수 있습니다.
- **민감 정보 보호**: 복사한 카드 번호, API 키, 개인 키, 주민등록번호는 기록에서 가려지고, 3분 뒤 클립보드에서, 10분 뒤 모든
  기기에서 지워집니다. **앱 잠금**을 켜면 기록을 보기 전에 Touch ID, Face ID, Windows Hello, 휴대폰 화면 잠금으로 확인합니다.
- **빠른 실행**: iPhone은 최근 항목 위젯, 제어 센터, 단축어 동작, Android는 홈 화면 위젯과 빠른 설정 타일, Mac은 공유 메뉴(설정에서
  한 번 켜기)와 서비스 메뉴, 단축어, Windows는 공유 창(Microsoft Store 버전)
- **플랫폼다운 완성도**: macOS 26 Liquid Glass, Windows 11 Mica, Android Material You · 라이트/다크 · 한국어, 영어,
  일본어, 중국어(간체·번체), 스페인어, 독일어 · 키보드 중심 데스크톱 패널

## 설치

### Mac

1. [**Mac App Store**](https://apps.apple.com/app/id6826568136?platform=mac)에서 설치하세요. [릴리스](https://github.com/ivLis-Studio/nearclip/releases/latest)에서 **Nearclip-macOS.zip**을 받았다면 압축을 풀고 응용 프로그램 폴더로 옮기세요. 직접 받은 버전은 새 버전이 나오면 알려 주고, 버튼 하나로 업데이트합니다.
2. Nearclip을 열면 메뉴 막대에서 사용할 수 있습니다. <kbd>⌃⌘V</kbd>로 기록을 엽니다.
3. Nearclip이 처음 클립보드를 읽을 때 macOS가 묻습니다. **항상 허용**을 고르세요(시스템 설정 › 개인정보 보호 및 보안 ›
   다른 앱에서 붙여넣기). **로컬 네트워크** 접근도 허용하세요.

macOS 14 이상, Apple 실리콘과 Intel 모두 지원합니다.

### Windows

[**Microsoft Store**](https://apps.microsoft.com/detail/9PNQ3Z9S83QS)에서 받으세요. 스토어 버전은 Microsoft의 서명을 받았고
업데이트도 알아서 됩니다.

GitHub에서 직접 받을 수도 있습니다.

1. [릴리스](https://github.com/ivLis-Studio/nearclip/releases/latest)에서 **Nearclip-Windows-x64.zip**(스냅드래곤 PC는
   **Nearclip-Windows-arm64.zip**)을 내려받아 아무 곳에나 압축을 풀고 `Nearclip.exe`를 실행하세요.
2. ZIP 버전은 아직 코드 서명 전이라 SmartScreen이 "**Windows의 PC 보호**"를 띄우면 **추가 정보 › 실행**을 누르세요. 그다음부터는
   새 버전이 나오면 알려 주고, 버튼 하나로 업데이트합니다.
3. 방화벽이 물어보면 **개인 네트워크**에서 허용하세요. 시작 화면과 설정에서 방화벽 상태와 *허용…* 버튼을 볼 수 있습니다.

Windows 10 1809 이상 또는 Windows 11(x64, Arm64)에서 동작합니다. ZIP 버전은 폴더 하나로 완결되어 설치 프로그램도, .NET
설치도 필요 없습니다. 알림 영역에서 지내며, <kbd>Win</kbd> <kbd>Alt</kbd> <kbd>V</kbd>로 기록을 엽니다.

### Android

1. [**Google Play**](https://play.google.com/store/apps/details?id=studio.ivlis.nearclip)에서 설치하세요. [릴리스](https://github.com/ivLis-Studio/nearclip/releases/latest)에서 **Nearclip-Android.apk**를 받았다면 휴대폰에서 열고, 안내가 뜨면 브라우저의 알 수 없는 앱 설치를 허용하세요.
2. 앱을 닫아도 클립을 받으려면 **백그라운드에서 연결 유지**를 켜 두세요. 알림에서 연결 상태와 받은 클립을 확인할 수 있습니다.
3. 선택: 설정 › **복사한 항목 바로 Nearclip에 불러오기**를 켜면 [Shizuku](https://shizuku.rikka.app)로 텍스트와 링크를
   복사하자마자 보냅니다. 설정 화면이 과정을 안내하며, 켜기 전에는 아무것도 바뀌지 않습니다.

Android 8 이상에서 동작합니다.

### iPhone과 iPad

[**App Store**](https://apps.apple.com/app/id6826568136)에서 설치하세요. IPA를 AltStore나 SideStore로 설치하거나 직접 빌드할 수도 있습니다.

**AltStore·SideStore로 설치**

1. [릴리스](https://github.com/ivLis-Studio/nearclip/releases/latest)에서 **Nearclip-iOS.ipa**를 내려받으세요.
2. [AltStore](https://altstore.io)나 [SideStore](https://sidestore.io)의 *My Apps*에서 <b>+</b>를 누르고 파일을 고르세요.
   설치하면서 내 Apple ID로 서명됩니다.
3. 무료 Apple ID라면 7일마다 앱에서 새로고침하세요.

**직접 빌드**(몇 분이면 됩니다)

1. Xcode와 [XcodeGen](https://github.com/yonaskolb/XcodeGen)(`brew install xcodegen`)을 설치하고, 내장 Tailscale
   라이브러리를 빌드하세요: `tailnet/build.sh apple`(Go 필요, [tailnet/README.md](tailnet/README.md) 참고).
2. `cd apple && xcodegen generate && open Nearclip.xcodeproj`
3. **NearclipiOS** 스킴을 고르고 *Signing & Capabilities*에서 내 Apple ID를 팀으로 선택한 뒤 iPhone이나 iPad에서
   실행하세요. 무료 Apple ID로 설치한 앱은 7일마다 다시 설치해야 합니다.

iOS 17 이상에서 동작합니다.

### 기기 추가

이미 설정한 기기에서 **기기 추가**를 여세요.

- **휴대폰**: 카메라 앱으로 QR 코드를 찍으세요. Nearclip이 아직 없으면 설치부터 안내하고, 있으면 바로 연결합니다. 앱 안의 스캐너로 찍어도 됩니다.
- **컴퓨터**: *주변 기기*에서 고르고 두 화면에 같은 6자리 코드가 떴는지 확인하세요.
- 기기 간 검색을 막는 **게스트·회사 Wi‑Fi**: *주소로 연결*을 쓰세요.
- **서로 다른 네트워크**: 기기마다 **원격 연결**을 켜고 같은 무료 Tailscale 계정으로 로그인하세요.

## 동작 방식

```
 Mac ──────────── Windows PC         • 기기 찾기: DNS-SD 서비스 _nearclip._tcp (Bonjour / mDNS)
  │  ╲          ╱    │               • 전송: 기기 쌍마다 TCP 연결 하나, 길이 접두 프레임
  │    ╲      ╱      │               • 암호화: P-256 ECDH(일회용 키) + HKDF-SHA256 + AES-256-GCM
 iPhone ──── Android                  • 한 기기에서 받은 클립은 다른 기기로 전달(ID로 중복 제거)
```

- 설치할 때마다 무작위 256비트 키를 가진 **그룹**이 만들어지고, 연결(페어링)은 QR 비밀값이나 6자리 숫자 비교(커밋먼트
  포함 — 중간자가 숫자를 맞출 수 없음)로 인증된 채널을 통해 새 기기에 그 키를 전달합니다.
- 연결마다 그룹 키에 묶인 일회용 ECDH 핸드셰이크로 전방 보안을 제공하며, 클립·기기 목록·연결 결과는 모두 암호화됩니다.
  통신 규격은 [docs/PROTOCOL.md](docs/PROTOCOL.md)에, 검증 데이터는 [spec/test-vectors.json](spec/test-vectors.json)에
  있으며 Swift·Kotlin·C# 엔진이 모두 통과합니다.
- **원격 연결**([PROTOCOL.md §10](docs/PROTOCOL.md), [tailnet/](tailnet/README.md)): 앱마다 [tsnet](https://tailscale.com/kb/1244/tsnet)
  노드를 사용자 공간에서 실행합니다(WireGuard와 gVisor 네트워크 스택, 시스템 VPN 아님). 노드 이름은 `nearclip-<기기>-<id>`이고,
  같은 그룹의 기기들은 테일넷 기기 목록에서 이 이름으로 서로를 찾아 노드를 통해 연결합니다. NAT 통과가 되면 직접, 안 되면
  Tailscale 중계(DERP)를 거칩니다. Nearclip 세션과 암호화는 WireGuard 안에서 그대로 돌기 때문에, Tailscale 조정 서버는 기기
  이름과 주소만 볼 뿐 클립은 볼 수 없습니다.
- 제품·UX 결정(용어, 흐름, 플랫폼별 화면)은 [docs/DESIGN.md](docs/DESIGN.md)에 있습니다.

## 개인정보

Nearclip에는 서버도, 계정도, 분석이나 원격 측정도 없습니다. 기록은 내가 정한 기간(기본 30일) 동안 내 기기에만 남고,
클립을 지우면 모든 기기에서 지워집니다. 전체 방침은 [웹사이트](https://ivlis-studio.github.io/nearclip/privacy.html#ko)에
한국어와 영어로 있습니다.

## 소스에서 빌드

| 폴더 | 내용 |
|---|---|
| [apple/](apple) | macOS·iOS 앱(XcodeGen 프로젝트)과 Swift 엔진 **NearclipKit**, CLI |
| [windows/](windows/README.md) | WinUI 3 앱과 C# 엔진 |
| [android/](android/README.md) | Android 앱, Kotlin 엔진(`:core`), 상호 운용 CLI |
| [tailnet/](tailnet/README.md) | 네 앱이 함께 쓰는 내장 Tailscale 라이브러리(Go) |
| [docs/](docs), [spec/](spec) | 프로토콜, 디자인 문서, 플랫폼 공통 테스트 벡터 |
| [tools/](tools) | 상호 운용 러너와 인수 테스트 스크립트 |
| [design/](design) | 플랫폼별 앱 아이콘 |
| [promo/](promo/README.md) | 코드로 렌더링한 소개 영상 |
| [website/](website/README.md) | [ivlis-studio.github.io/nearclip](https://ivlis-studio.github.io/nearclip/) |

**먼저 내장 Tailscale 라이브러리.** 원격 연결에는 플랫폼마다 작은 Go 라이브러리가 필요하며, Xcode·Gradle·.NET 밖에서
빌드합니다(없으면 앱 빌드가 친절한 메시지와 함께 멈춥니다).

```sh
tailnet/build.sh all              # Go(tailnet/go.mod), Xcode, Android NDK, llvm-mingw — tailnet/README.md 참고
```

`apple/NearclipKit/Binaries/NCTailnet.xcframework`, `android/app/src/main/jniLibs/*/libnctailnet.so`,
`windows/native/win-*/nctailnet.dll`(모두 gitignore 대상)을 만들고 `tailnet/notices/THIRD_PARTY_NOTICES.txt`를 갱신합니다.

**macOS·iOS** — Xcode 16 이상(Xcode 27로 빌드·테스트), XcodeGen:

```sh
cd apple
xcodegen generate                 # Nearclip.xcodeproj(커밋되어 있음), 스킴 Nearclip(macOS)·NearclipiOS
scripts/build-release.sh          # 유니버설 dist/Nearclip-macOS.zip, ad-hoc 서명
SIGN_IDENTITY="Developer ID Application: …" NOTARY_PROFILE=<notarytool 프로필> scripts/build-release.sh   # 공증까지
scripts/build-ipa.sh              # AltStore·SideStore용 dist/Nearclip-iOS.ipa, ad-hoc 서명
scripts/build-ipa.sh <NearclipiOS.xcarchive>   # …또는 App Store에 올린 아카이브 같은 기존 아카이브를 다시 포장
```

**Android** — [android/README.md](android/README.md) 참고. `android/scripts/build-release.sh`가 R8 릴리스를 빌드하고 릴리스
키로 서명합니다. **Windows** — [windows/README.md](windows/README.md) 참고(`dotnet publish`, .NET 10 SDK만 있으면 되고
Visual Studio는 필요 없습니다).

## 테스트

| 테스트 | 명령 |
|---|---|
| Swift 엔진(벡터 + localhost 연결·동기화 시나리오) | `cd apple/NearclipKit && swift test` |
| Kotlin 엔진 | `cd android && ./gradlew :core:test` |
| C# 엔진 | `cd windows && dotnet test --project tests/Nearclip.Core.Tests/Nearclip.Core.Tests.csproj` |
| Tailnet 브리지(Go, 프로세스 내 조정 서버 대상) | `cd tailnet && go test ./...` |
| **구현 간 상호 운용**(Swift × Kotlin × C#, 336개 시나리오. 연결, 그룹 합치기, 동기화, 파일, 원격 연결, 1.6부터 1.9까지의 새 기능) | `python3 tools/interop/run.py` |
| iOS UI 흐름(시작 → 연결 → 밀린 내용 → 보내기, 원격, 라이선스) | `xcodebuild test -scheme NearclipiOS …` (`apple/iOSUITests` 참고) |
| 데스크톱에서 마우스와 키보드로 조작하는 Windows 앱(연결, 합치기, 모든 화면 캡처, Windows에서 실행) | `python tools/acceptance/windows_ci.py --shots DIR` |
| 데스크톱에서 마우스와 키보드로 조작하는 Mac 앱(텍스트 편집기·Safari·Chrome에 붙여넣기, 모든 화면 캡처, 아무도 쓰지 않는 Mac에서 실행) | `python3 tools/acceptance/mac_ci.py --shots DIR` |
| 에뮬레이터의 Android 앱(모든 기기 테스트, 화면 캡처) | `tools/acceptance/android_ci.sh DIR` |
| macOS 인수 데모(실제 앱 + 가상 기기) | `python3 apple/tools/demo.py` |
| 실제 앱의 큰 이미지 진행률(천천히 보내는 기기, 스크린샷) | `tools/acceptance/mac_transfer.py`, `windows_transfer.py`, `android_transfer.py`, `apple/tools/ios_transfer.py` |
| 실제 앱의 인증번호(에뮬레이터의 실제 문자, 모든 플랫폼의 “복사할까요?”) | `tools/acceptance/mac_code.py`, `windows_code.py`, `android_code.py`, `apple/tools/ios_code.py [--intent]` |
| Windows에서 되돌아오는 복사 없음(같은 텍스트, CRLF, 되돌려 놓은 클립, 비트맵→PNG) | `python3 tools/acceptance/windows_echo.py` |
| 실제 앱의 원격 연결(일회용 Tailscale 조정 서버) | `apple/tools/remote_demo.py`, `apple/tools/ios_remote.py`, `tools/acceptance/android_remote.py`, `windows_remote.py` |
| 실제 Tailscale 서비스 대상 원격 연결(사람이 로그인) | `python3 tools/acceptance/real_remote.py` |
| 웹사이트(두 언어, 실시간 데모, 영상, 휴대폰 레이아웃) | `cd website && npm install && npm test` |

<details>
<summary><b>지금까지 검증한 것</b></summary>

- **엔진**: Swift 280개, Kotlin 299개, C# 697개 테스트와 Go 브리지 테스트. `spec/`의 모든 값(프로토콜, 인증번호, 링크, 색상, 전화번호, 날짜,
  사진 위치 정보, 폴더 이름, 규칙, 링크의 제목과 사진, 검색, 텍스트의 종류, 기기의 신원, 백업), 실제 localhost 연결·동기화 시나리오, 다른 기기에서 온 손상되거나 악의적인 데이터,
  테일넷 연결·검색 로직. 세 엔진이 함께 쓰는 함수는 무작위 입력으로도 서로 비교했습니다.
- **상호 운용**: `tools/interop/run.py`가 Swift × Kotlin × C# **336/336** 시나리오 통과(모든 방향의 QR·코드 연결, 한국어+이모지
  실시간 텍스트, 여러 조각 이미지, 모든 기기에서 삭제, 재시작 후 밀린 내용, 제거, 제거한 기기 다시 추가, 모든 순열의 3단계
  메시 전달, 모든 쌍의 이미지 진행률, 원격: 모든 쌍이 LAN에서 연결한 뒤 원격 연결로 다시 만나 테일넷으로 서로를 찾고 양방향 동기화).
  3단계 전달을 거쳐도 인증번호 표시가 유지됩니다. 1.6에서 추가된 것은 꺼져 있거나 전에 제거된 기기가 있는 그룹 합치기, 다른 기기에서
  링크 열기, 배터리 표시, 이미지 속 글자, 위치를 지운 사진, 연결 확인입니다. 1.7에서 추가된 것은 폴더, 링크 제목, 기기별 규칙과 시간대, 파일 크기 한도, 백업, 앱 이름입니다.
  1.8에서 추가된 것은 키워드, 링크 사진, 검색, 다른 기기가 연결되기 직전에 복사한 내용입니다. 1.9에서 추가된 것은 기기를 제거할 때 꺼져 있던 기기, 양쪽에서 각각
  기기를 제거한 경우, 전체 기록, 저절로 채워지는 폴더, 거두기입니다. 일부 기기가 1.8일 때의 1,959가지 조합도 통과하고, 한 기기를 1.9로 올렸다가
  1.8로 내리고 다시 1.9로 올려도 갖고 있던 것이 모두 남습니다.
- **1.10 실제 앱 확인**: macOS 15, 26, 27의 Mac 앱과 호스팅된 Windows 데스크톱의 Windows 앱을 실제 키와 마우스로 조작했습니다. 단축키를 누른 채
  항목 고르기, 목록 위의 폴더에 끌어다 놓기, 화면 아래에 펼친 카드 누르기, Windows 설정의 모든 페이지와 검색을 확인했습니다. 직접 내려받는 Mac과
  Windows 버전은 더 새로운 버전으로 스스로 바뀌었고, 서명이 없거나 손상되었거나 더 새롭지 않은 파일은 거부했습니다. iPhone 앱은 시뮬레이터에서,
  Android 앱은 Android 8, 10, 14, 16, 17에서 확인했고, 17에서는 로컬 네트워크 권한이 있을 때와 없을 때를 모두 봤습니다. 토스와 카카오페이 링크는 실제
  휴대폰에서 열어 봤습니다.
- **1.9 실제 앱 확인**: macOS 15와 26의 Mac 앱과 호스팅된 Windows 데스크톱의 Windows 앱을 실제 키와 마우스로 조작했습니다. ‘전화번호’와 ‘어제’로 검색하기,
  찾은 항목의 앞뒤 기록 보기, 저절로 채워지는 폴더, 표의 칸을 나눠 차례로 붙여넣기, 휴대폰에 온 인증번호를 Safari와 Edge에 입력하기, 열어 둔 기록 창,
  항목 9,000개가 든 기록을 확인했습니다. iPhone 앱은 시뮬레이터에서, Android 앱은 Android 8, 11, 13, 16에서 확인했습니다. 블루투스는 모의 장치로만,
  세 엔진의 모든 조합에서 확인했습니다.
- **1.8 실제 앱 확인**: macOS 15, 26, 27의 Mac 앱과 호스팅된 Windows 데스크톱의 Windows 앱을 실제 키와 마우스로 조작했습니다. 기록 창의 두 모양에서
  항목을 골라 앞에 있는 앱에 붙여넣기, 검색과 키워드에 아직 다 쓰지 않은 한글 넣기, 카드를 끌어 폴더와 다른 앱에 놓기, 페이지 사진이 있는 링크를
  확인했습니다. 전체 화면 앱 위에서도, 옆이나 아래에 놓인 두 번째 화면에서도 열어 봤고, Windows에서는 화면마다 배율을 다르게 했습니다. iPhone 앱은
  시뮬레이터에서, Android 앱은 Android 8, 10, 11, 13, 14, 16에서 확인했습니다. 모든 화면을 라이트와 다크로, Windows에서는
  큰 글자, 150% 배율, 고대비 테마로도 살펴봤습니다.
- **1.7 실제 앱 확인**: macOS 15와 26의 Mac 앱, 호스팅된 Windows 데스크톱의 Windows 앱을 실제 키와 마우스로 조작했습니다. 차례로 붙여넣기는
  텍스트 편집기, Safari, Chrome, 메모장, Edge에서 이미지와 함께, 중간에 다른 것을 복사하면서, 클립보드를 읽는 다른 프로그램이 켜진 상태로도
  확인했습니다. iPhone 앱은 시뮬레이터에서, Android 앱은 Android 8, 11, 13, 16에서 확인했습니다. 모든 화면을 라이트와 다크로, Windows에서는
  큰 글자와 고대비 테마로도 살펴봤습니다.
- **1.6 실제 앱 확인**: 모든 새 기능을 Mac 앱(가상 기기 두 대와 연결), iPhone 시뮬레이터, Android 16 에뮬레이터, 그리고 호스팅된 Windows
  데스크톱의 Windows 앱에서 확인했습니다. Windows에서는 마우스와 키보드로 연결, 꺼진 기기가 있는 그룹 합치기, 되돌리기, 모든 메뉴, 여러 항목
  선택, 이미지 속 글자 검색, 화면 캡처에서 숨기기를 영어, 한국어, 독일어와 라이트, 다크, 고대비 테마, 큰 글자, 150% 배율로 확인했습니다.
- **1.1 실제 앱 확인**: Android 16 에뮬레이터에 실제 문자를 보내자 아무것도 누르지 않아도 번호만 다른 기기에 도착했고, 번호
  없는 문자는 아무것도 보내지 않았습니다. Android 16이 가린 영어 인증번호는 그렇다고 알렸고, 한 번 허용한 뒤에는 다음
  번호가 전달됐습니다. Windows 알림, macOS 캡슐, Android 알림·배너, iOS 배너가 클립보드를 건드리지 않고 “복사할까요?”를
  물었고, 복사·나중에가 그대로 동작했습니다. iOS *인증번호 보내기* 동작은 번호만 보냈습니다. Windows VM에서 같은 텍스트,
  줄바꿈만 다른 텍스트, 다른 앱이 되돌려 놓은 클립, 비트맵→PNG로 두 번 들어간 캡처가 다시 퍼지지 않았고, 네 앱 모두
  일시정지 중 원격 연결을 *일시정지됨*으로 표시합니다.
- **실제 앱의 큰 이미지 진행률**(10.6MB 사진을 0.9MB/s로 보내는 기기): macOS 앱, Windows 11 ARM64 VM, Android 16 에뮬레이터,
  iPhone 시뮬레이터가 *…에서 이미지 받는 중*과 *준비 중…*, 늘어나는 용량을 보여 준 뒤 같은 자리에서 *…에서 복사됨*으로 바뀌고
  클립보드에 이미지가 들어갔습니다. 알림 취소, 전송 중 끊김, 자동 복사 끔도 설계대로 동작했습니다.
- **배포 빌드 자체**: macOS zip을 격리된 인스턴스로 실행(Developer ID 서명, 공증 티켓, 유니버설 바이너리, 연결, 양방향 텍스트),
  Android 릴리스 APK, Windows arm64·x64 빌드(링크로 연결, Windows 클립보드로 양방향 텍스트). 이어서 네 앱을 한 그룹으로
  (macOS 빌드, Windows VM, Android 에뮬레이터, iPhone 시뮬레이터): 각 기기가 보낸 텍스트를 나머지 세 기기가 받았고,
  출처도 정확했습니다.
- **실제 앱, 한 그룹**(macOS 앱, iPhone·iPad 시뮬레이터, Android 16 에뮬레이터, Windows 11 ARM64 VM): 플랫폼마다 복사한
  클립이 나머지 모든 기기에 도착. Mac끼리, Mac ↔ iOS, Mac ↔ Windows, Android → Mac의 Bonjour/mDNS 검색, 6자리 코드가
  일치하는 코드 연결, 비밀번호 관리자 항목 건너뛰기.
- **원격 연결**(일회용 Tailscale 조정 서버, 실제 tsnet·WireGuard·DERP 코드): 네 앱 모두 LAN으로 닿지 않는 기기를
  *연결됨 · 원격*으로 표시하고 클립을 받았습니다. **실제 Tailscale 서비스**: macOS 앱과 Android 앱이 로그인한 뒤, LAN
  경로를 끊자 서로를 *연결됨 · 원격*으로 표시하고 직접 WireGuard 경로로 양방향 동기화했습니다.
- **아직 검증하지 못한 것**: 이번 확인에서의 실제 휴대폰과 실제 Windows PC(1.6부터 1.10까지의 새 기능, 실제 휴대폰의 문자·카카오톡 인증번호 포함), 실제 기기 사이의
  블루투스, ARM64 Windows, 서로 다른 실제 네트워크(인터넷을 건너는 NAT 통과와 DERP 중계), 실제 Tailscale 서비스에서의 iPhone·Windows, 배터리 사용량(에뮬레이터에서만 쟀습니다),
  iPhone에서의 토스·카카오페이 링크, iOS 27.

</details>

## 제한 사항

- 원격 연결 없이는 기기들이 **같은 로컬 네트워크**에 있어야 합니다. 기기 간 통신이나 mDNS를 막는 게스트·회사 Wi‑Fi에서는
  *주소로 연결*을 쓰세요. 원격 연결은 기기마다 무료 Tailscale 계정 로그인이 필요하며, 직접 경로가 없으면 Tailscale 중계를
  거칩니다(여전히 종단 간 암호화, 대신 느림). 접근 규칙을 바꾼 테일넷은 기기 사이 TCP 45821을 허용해야 합니다.
- iOS는 Nearclip이 열려 있는 동안만 동기화합니다(iOS가 백그라운드 클립보드 접근을 허용하지 않음). 열자마자 밀린 내용을
  받고, 가장 최근 클립을 자동으로 복사할 수 있습니다. 원격 연결도 마찬가지입니다.
- Android 10 이상은 앞에 떠 있는 앱만 클립보드를 읽을 수 있어서, Shizuku로 즉시 불러오기를 켜지 않으면 앱·타일·알림·공유·
  텍스트 선택 메뉴로 보냅니다(루팅하지 않은 폰은 재부팅 후 Shizuku를 다시 시작해야 하고, Android 12 이상은 복사할 때마다
  클립보드 접근 알림이 뜰 수 있습니다). 받기는 백그라운드에서 됩니다.
- 기기를 제거하면 나머지 기기의 암호 키가 바뀝니다. 제거한 기기가 그때까지 받은 기록은 그 기기에 남습니다. 1.9보다 오래된 버전을 쓰는
  기기가 그때 꺼져 있었다면 다시 연결해야 합니다.
- Mac App Store 버전은 다른 앱에 대신 붙여넣거나 인증번호를 입력할 수 없습니다. App Store가 허용하지 않아서 복사까지만 합니다. 직접
  다운로드 버전에는 있습니다.
- 블루투스 연결은 베타입니다. 기기에 따라 연결이 안 될 수 있고, Android는 12 이상에서, iPhone과 iPad에서는 Nearclip이 열려 있는 동안만 됩니다.
- GitHub의 Windows ZIP은 아직 코드 서명 전이라 내려받은 파일에 SmartScreen 경고가 뜨고, 설치 프로그램 대신 폴더 하나로
  배포됩니다. Microsoft Store 버전은 서명되어 있고 다른 스토어 앱처럼 설치됩니다.
  Android APK는 Nearclip 릴리스 키로 서명되어 있어, 예전 테스트 빌드를 설치했다면 먼저 삭제해야 합니다.

## 스크린샷

<p align="center"><img src="docs/screenshots/mac-bar-ko.webp" width="100%" alt="Mac 화면 아래에 카드로 펼친 기록"><br><sub>Mac · 화면 아래에 펼친 기록</sub></p>

<table>
<tr>
<td align="center" valign="top" width="25%"><img src="docs/screenshots/mac-popup-ko.webp" alt="Mac 앱의 기록 팝업"><br><sub>Mac · ⌃⌘V</sub></td>
<td align="center" valign="top" width="25%"><img src="docs/screenshots/windows-popup-ko.webp" alt="Windows 앱의 기록 팝업"><br><sub>Windows · Win+Alt+V</sub></td>
<td align="center" valign="top" width="25%"><img src="docs/screenshots/android-history-ko.webp" alt="Android 휴대폰의 기록"><br><sub>Android</sub></td>
<td align="center" valign="top" width="25%"><img src="docs/screenshots/iphone-history-ko.webp" alt="iPhone의 기록"><br><sub>iPhone</sub></td>
</tr>
<tr>
<td align="center" valign="top"><img src="docs/screenshots/windows-code-ko.webp" alt="휴대폰에 온 인증번호와 Microsoft Edge에 입력하는 버튼"><br><sub>Windows · 휴대폰에 온 인증번호를 클릭 한 번으로</sub></td>
<td align="center" valign="top"><img src="docs/screenshots/mac-queue-ko.webp" alt="표의 칸 네 개 중 두 개를 붙여넣은 모습"><br><sub>Mac · 표의 칸을 하나씩 차례로</sub></td>
<td align="center" valign="top"><img src="docs/screenshots/android-qr-ko.webp" alt="다른 휴대폰이 찍어서 설치하고 연결하는 QR 코드"><br><sub>Android · 설치부터 연결까지 QR 코드 하나로</sub></td>
<td align="center" valign="top"><img src="docs/screenshots/iphone-take-back-ko.webp" alt="기기 3대로 보냈다는 알림과 거두기 버튼"><br><sub>iPhone · 방금 보낸 것 거두기</sub></td>
</tr>
</table>

<p align="center"><img src="docs/screenshots/windows-search-ko.webp" width="100%" alt="Windows에서 ‘어제 전화번호’로 찾은 항목 두 개"><br><sub>Windows · 기억나는 대로 검색</sub></p>

<p align="center"><sub>실제 앱 화면이고, 이름과 번호는 지어낸 것입니다.</sub></p>

## 서드파티 소프트웨어

원격 연결에는 오픈 소스 소프트웨어가 들어 있습니다: Tailscale(BSD-3-Clause), wireguard-go(MIT), gVisor(Apache-2.0),
Go 표준 라이브러리(BSD-3-Clause) 및 기타 Go 모듈. 라이선스 전문은
[tailnet/notices/THIRD_PARTY_NOTICES.txt](tailnet/notices/THIRD_PARTY_NOTICES.txt)와 각 앱의 정보 › 오픈 소스 라이선스에
있습니다. Android의 선택 기능인 즉시 불러오기는 Shizuku API(MIT)를 쓰며,
라이선스 전문은 Android 앱의 설정 › 오픈 소스 라이선스에 있습니다. 웹사이트는 [Lucide](https://lucide.dev) 아이콘(ISC)을 씁니다.

## 라이선스

MIT © 2026 ivLis Studio

