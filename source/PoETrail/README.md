# PoE 플라즈마 잔상

YoloMouse 0.11.3 소스 포크에 추가한 PoE 1 전용 Windows 프로그램입니다. 포크의 커서 이미지를 트레이에 표시합니다. .NET Framework 4.x와 Windows 10/11 64비트가 필요합니다.

- 컴파일 및 렌더링 점검은 `powershell -NoProfile -File source/PoETrail/build.ps1 -Action Test`를 실행합니다.
- 현재 사용자에게 설치하려면 `powershell -NoProfile -File source/PoETrail/build.ps1 -Action Install`을 실행합니다.
- 시작 메뉴의 **PoE Plasma Trail**에서 엽니다. 트레이 아이콘 메뉴에서 잔상을 켜거나 종료합니다.

PoE 1이 활성화된 창 모드 또는 테두리 없는 전체 화면에서만 움직이는 포인터에 잔상을 그립니다. 원래 게임 커서를 표시한 채 무지개색 플라즈마 효과를 별도로 합성합니다. 잔상은 포인터가 멈추면 약 0.35초 뒤 사라집니다.

기존 0.11.3 게임 DLL과 설치 프로젝트는 이 실행기의 빌드에 포함되지 않습니다. 이 실행기는 게임에 코드를 삽입하거나 게임 설정을 수정하지 않습니다. 플라즈마는 독립 구현이며 최신 상용판의 그래픽 파일을 사용하지 않습니다.
