# macro

ScreenRule은 LD플레이어 인스턴스별로 화면을 읽어 설정한 동작을 실행하는 Windows x64 앱입니다.

## 실행

1. `ScreenRule.exe`를 실행합니다.
2. 실제 게임에 연결할 때는 LD 설치 폴더의 `adb.exe`를 선택하고 해당 기기를 추가합니다.
3. 판정용 PNG는 `images` 폴더에 보관하고 각 LD 탭의 설정에서 선택합니다.

## 개발

프로젝트 폴더에서 PowerShell로 `.\Build.ps1`을 실행하면 같은 위치에 `ScreenRule.exe`가 생성됩니다.

기능별 설정은 [사용 설명서](README.txt)에 정리되어 있습니다.
