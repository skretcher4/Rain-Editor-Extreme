// Rain Editor Xtreme Studio v1.0 - single-canvas immediate-mode Win32/OpenGL GUI
// Built freestanding with clang/lld; standard Win32 child controls are intentionally not used for the Studio shell.

#define WIN32_LEAN_AND_MEAN 1

// ---- minimal Win32 ABI ------------------------------------------------------
typedef void* HANDLE; typedef HANDLE HWND; typedef HANDLE HINSTANCE; typedef HANDLE HICON; typedef HANDLE HCURSOR;
typedef HANDLE HBRUSH; typedef HANDLE HFONT; typedef HANDLE HDC; typedef HANDLE HGDIOBJ; typedef HANDLE HPEN;
typedef HANDLE HDROP; typedef HANDLE HGLOBAL; typedef HANDLE HMENU; typedef HANDLE HBITMAP; typedef HANDLE HMODULE; typedef HANDLE HGLRC;
typedef void* LPVOID; typedef const void* LPCVOID; typedef wchar_t WCHAR; typedef WCHAR* LPWSTR; typedef const WCHAR* LPCWSTR;
typedef char CHAR; typedef char* LPSTR; typedef const char* LPCSTR;
typedef unsigned char BYTE; typedef unsigned short WORD; typedef unsigned int UINT; typedef unsigned long DWORD;
typedef long LONG; typedef long long LONGLONG; typedef unsigned long long ULONGLONG; typedef long long LONG_PTR;
typedef unsigned long long ULONG_PTR; typedef ULONG_PTR WPARAM; typedef LONG_PTR LPARAM; typedef LONG_PTR LRESULT; typedef int BOOL;
typedef unsigned short ATOM; typedef DWORD COLORREF; typedef unsigned long long SIZE_T; typedef void* PIDLIST_ABSOLUTE;

typedef LRESULT (__stdcall *WNDPROC)(HWND,UINT,WPARAM,LPARAM);
typedef BOOL (__stdcall *WNDENUMPROC)(HWND,LPARAM);
typedef DWORD (__stdcall *LPTHREAD_START_ROUTINE)(LPVOID);

struct POINT { LONG x,y; }; struct RECT { LONG left,top,right,bottom; };
struct PAINTSTRUCT { HDC hdc; BOOL fErase; RECT rcPaint; BOOL fRestore; BOOL fIncUpdate; BYTE rgbReserved[32]; };
struct WNDCLASSEXW { UINT cbSize,style; WNDPROC lpfnWndProc; int cbClsExtra,cbWndExtra; HINSTANCE hInstance; HICON hIcon; HCURSOR hCursor; HBRUSH hbrBackground; LPCWSTR lpszMenuName,lpszClassName; HICON hIconSm; };
struct MSG { HWND hwnd; UINT message; WPARAM wParam; LPARAM lParam; DWORD time; POINT pt; DWORD lPrivate; };
struct SECURITY_ATTRIBUTES { DWORD nLength; LPVOID lpSecurityDescriptor; BOOL bInheritHandle; };
struct STARTUPINFOW { DWORD cb; LPWSTR lpReserved,lpDesktop,lpTitle; DWORD dwX,dwY,dwXSize,dwYSize,dwXCountChars,dwYCountChars,dwFillAttribute,dwFlags; WORD wShowWindow,cbReserved2; BYTE* lpReserved2; HANDLE hStdInput,hStdOutput,hStdError; };
struct PROCESS_INFORMATION { HANDLE hProcess,hThread; DWORD dwProcessId,dwThreadId; };
struct OPENFILENAMEW { DWORD lStructSize; HWND hwndOwner; HINSTANCE hInstance; LPCWSTR lpstrFilter; LPWSTR lpstrCustomFilter; DWORD nMaxCustFilter,nFilterIndex; LPWSTR lpstrFile; DWORD nMaxFile; LPWSTR lpstrFileTitle; DWORD nMaxFileTitle; LPCWSTR lpstrInitialDir,lpstrTitle; DWORD Flags; WORD nFileOffset,nFileExtension; LPCWSTR lpstrDefExt; LPARAM lCustData; LPVOID lpfnHook; LPCWSTR lpTemplateName; LPVOID pvReserved; DWORD dwReserved,FlagsEx; };
struct BROWSEINFOW { HWND hwndOwner; PIDLIST_ABSOLUTE pidlRoot; LPWSTR pszDisplayName; LPCWSTR lpszTitle; UINT ulFlags; LPVOID lpfn; LPARAM lParam; int iImage; };
struct WIN32_FIND_DATAW { DWORD dwFileAttributes; DWORD ftCreationTimeLow,ftCreationTimeHigh,ftLastAccessTimeLow,ftLastAccessTimeHigh,ftLastWriteTimeLow,ftLastWriteTimeHigh,nFileSizeHigh,nFileSizeLow,dwReserved0,dwReserved1; WCHAR cFileName[260]; WCHAR cAlternateFileName[14]; DWORD dwFileType,dwCreatorType,wFinderFlags; };
struct INITCOMMONCONTROLSEX { DWORD dwSize,dwICC; };
struct NMHDR { HWND hwndFrom; ULONG_PTR idFrom; int code; };
struct NMLISTVIEW { NMHDR hdr; int iItem,iSubItem; UINT uNewState,uOldState,uChanged; POINT ptAction; LPARAM lParam; };
struct LVITEMW { UINT mask; int iItem,iSubItem; UINT state,stateMask; LPWSTR pszText; int cchTextMax,iImage; LPARAM lParam; int iIndent,iGroupId; UINT cColumns; UINT* puColumns; int* piColFmt; int iGroup; };
struct LVCOLUMNW { UINT mask; int fmt,cx; LPWSTR pszText; int cchTextMax,iSubItem,iImage,iOrder,cxMin,cxDefault,cxIdeal; };
struct DRAWITEMSTRUCT { UINT CtlType,CtlID,itemID,itemAction,itemState; HWND hwndItem; HDC hDC; RECT rcItem; ULONG_PTR itemData; };
struct MINMAXINFO { POINT ptReserved,ptMaxSize,ptMaxPosition,ptMinTrackSize,ptMaxTrackSize; };
struct GdiplusStartupInput { UINT GdiplusVersion; void* DebugEventCallback; BOOL SuppressBackgroundThread; BOOL SuppressExternalCodecs; };
typedef void GpImage; typedef void GpGraphics; typedef int GpStatus;
struct GpRect { int X,Y,Width,Height; };
struct GpBitmapData { UINT Width,Height; int Stride; int PixelFormat; void* Scan0; ULONG_PTR Reserved; };
struct BITMAPINFOHEADER { DWORD biSize; LONG biWidth,biHeight; WORD biPlanes,biBitCount; DWORD biCompression,biSizeImage; LONG biXPelsPerMeter,biYPelsPerMeter; DWORD biClrUsed,biClrImportant; };
struct RGBQUAD { BYTE rgbBlue,rgbGreen,rgbRed,rgbReserved; };
struct BITMAPINFO { BITMAPINFOHEADER bmiHeader; RGBQUAD bmiColors[1]; };
struct PIXELFORMATDESCRIPTOR { WORD nSize,nVersion; DWORD dwFlags; BYTE iPixelType,cColorBits,cRedBits,cRedShift,cGreenBits,cGreenShift,cBlueBits,cBlueShift,cAlphaBits,cAlphaShift,cAccumBits,cAccumRedBits,cAccumGreenBits,cAccumBlueBits,cAccumAlphaBits,cDepthBits,cStencilBits,cAuxBuffers,iLayerType,bReserved; DWORD dwLayerMask,dwVisibleMask,dwDamageMask; };
typedef unsigned int GLuint; typedef int GLint; typedef unsigned int GLenum; typedef int GLsizei; typedef float GLfloat; typedef char GLchar;

// ---- imports ---------------------------------------------------------------
#define DLLIMPORT extern "C" __declspec(dllimport)
DLLIMPORT HINSTANCE __stdcall GetModuleHandleW(LPCWSTR);
DLLIMPORT DWORD __stdcall GetModuleFileNameW(HMODULE,LPWSTR,DWORD);
DLLIMPORT LPWSTR __stdcall GetCommandLineW();
DLLIMPORT DWORD __stdcall GetEnvironmentVariableW(LPCWSTR,LPWSTR,DWORD);
DLLIMPORT BOOL __stdcall SetEnvironmentVariableW(LPCWSTR,LPCWSTR);
DLLIMPORT DWORD __stdcall GetActiveProcessorCount(WORD);
DLLIMPORT void __stdcall ExitProcess(UINT);
DLLIMPORT BOOL __stdcall CreateProcessW(LPCWSTR,LPWSTR,LPVOID,LPVOID,BOOL,DWORD,LPVOID,LPCWSTR,STARTUPINFOW*,PROCESS_INFORMATION*);
DLLIMPORT BOOL __stdcall CreatePipe(HANDLE*,HANDLE*,SECURITY_ATTRIBUTES*,DWORD);
DLLIMPORT HANDLE __stdcall CreateFileW(LPCWSTR,DWORD,DWORD,SECURITY_ATTRIBUTES*,DWORD,DWORD,HANDLE);
DLLIMPORT BOOL __stdcall SetHandleInformation(HANDLE,DWORD,DWORD);
DLLIMPORT BOOL __stdcall ReadFile(HANDLE,LPVOID,DWORD,DWORD*,LPVOID);
DLLIMPORT BOOL __stdcall WriteFile(HANDLE,LPCVOID,DWORD,DWORD*,LPVOID);
DLLIMPORT BOOL __stdcall CloseHandle(HANDLE);
DLLIMPORT DWORD __stdcall WaitForSingleObject(HANDLE,DWORD);
DLLIMPORT BOOL __stdcall GetExitCodeProcess(HANDLE,DWORD*);
DLLIMPORT DWORD __stdcall GetCurrentProcessId();
DLLIMPORT HANDLE __stdcall OpenProcess(DWORD,BOOL,DWORD);
DLLIMPORT DWORD __stdcall GetLastError();
DLLIMPORT BOOL __stdcall DeleteFileW(LPCWSTR);
DLLIMPORT BOOL __stdcall CopyFileW(LPCWSTR,LPCWSTR,BOOL);
DLLIMPORT BOOL __stdcall MoveFileExW(LPCWSTR,LPCWSTR,DWORD);
DLLIMPORT BOOL __stdcall RemoveDirectoryW(LPCWSTR);
DLLIMPORT ULONG_PTR __stdcall SetTimer(HWND,ULONG_PTR,UINT,LPVOID);
DLLIMPORT BOOL __stdcall KillTimer(HWND,ULONG_PTR);
DLLIMPORT HANDLE __stdcall CreateThread(LPVOID,SIZE_T,LPTHREAD_START_ROUTINE,LPVOID,DWORD,DWORD*);
DLLIMPORT DWORD __stdcall GetFileAttributesW(LPCWSTR);
DLLIMPORT BOOL __stdcall CreateDirectoryW(LPCWSTR,LPVOID);
DLLIMPORT DWORD __stdcall GetPrivateProfileStringW(LPCWSTR,LPCWSTR,LPCWSTR,LPWSTR,DWORD,LPCWSTR);
DLLIMPORT BOOL __stdcall WritePrivateProfileStringW(LPCWSTR,LPCWSTR,LPCWSTR,LPCWSTR);
DLLIMPORT HANDLE __stdcall FindFirstFileW(LPCWSTR,WIN32_FIND_DATAW*);
DLLIMPORT BOOL __stdcall FindNextFileW(HANDLE,WIN32_FIND_DATAW*);
DLLIMPORT BOOL __stdcall FindClose(HANDLE);
DLLIMPORT HANDLE __stdcall GetProcessHeap();
DLLIMPORT LPVOID __stdcall HeapAlloc(HANDLE,DWORD,SIZE_T);
DLLIMPORT BOOL __stdcall HeapFree(HANDLE,DWORD,LPVOID);
DLLIMPORT void __stdcall Sleep(DWORD);
DLLIMPORT int __stdcall MultiByteToWideChar(UINT,DWORD,LPCSTR,int,LPWSTR,int);
DLLIMPORT int __stdcall WideCharToMultiByte(UINT,DWORD,LPCWSTR,int,LPSTR,int,LPCSTR,BOOL*);

DLLIMPORT ATOM __stdcall RegisterClassExW(const WNDCLASSEXW*);
DLLIMPORT HWND __stdcall CreateWindowExW(DWORD,LPCWSTR,LPCWSTR,DWORD,int,int,int,int,HWND,HMENU,HINSTANCE,LPVOID);
DLLIMPORT LRESULT __stdcall DefWindowProcW(HWND,UINT,WPARAM,LPARAM);
DLLIMPORT BOOL __stdcall ShowWindow(HWND,int); DLLIMPORT BOOL __stdcall UpdateWindow(HWND);
DLLIMPORT BOOL __stdcall GetMessageW(MSG*,HWND,UINT,UINT); DLLIMPORT BOOL __stdcall TranslateMessage(const MSG*); DLLIMPORT LRESULT __stdcall DispatchMessageW(const MSG*);
DLLIMPORT void __stdcall PostQuitMessage(int); DLLIMPORT BOOL __stdcall SetWindowTextW(HWND,LPCWSTR); DLLIMPORT int __stdcall GetWindowTextW(HWND,LPWSTR,int);
DLLIMPORT BOOL __stdcall GetClientRect(HWND,RECT*); DLLIMPORT BOOL __stdcall MoveWindow(HWND,int,int,int,int,BOOL);
DLLIMPORT BOOL __stdcall InvalidateRect(HWND,const RECT*,BOOL); DLLIMPORT LRESULT __stdcall SendMessageW(HWND,UINT,WPARAM,LPARAM); DLLIMPORT BOOL __stdcall PostMessageW(HWND,UINT,WPARAM,LPARAM);
DLLIMPORT HWND __stdcall SetFocus(HWND); DLLIMPORT HCURSOR __stdcall LoadCursorW(HINSTANCE,LPCWSTR); DLLIMPORT HICON __stdcall LoadIconW(HINSTANCE,LPCWSTR); DLLIMPORT HDC __stdcall BeginPaint(HWND,PAINTSTRUCT*); DLLIMPORT BOOL __stdcall EndPaint(HWND,const PAINTSTRUCT*);
DLLIMPORT int __stdcall FillRect(HDC,const RECT*,HBRUSH); DLLIMPORT int __stdcall DrawTextW(HDC,LPCWSTR,int,RECT*,UINT); DLLIMPORT HWND __stdcall SetCapture(HWND); DLLIMPORT BOOL __stdcall ReleaseCapture();
DLLIMPORT BOOL __stdcall GetCursorPos(POINT*); DLLIMPORT BOOL __stdcall ScreenToClient(HWND,POINT*); DLLIMPORT int __stdcall MessageBoxW(HWND,LPCWSTR,LPCWSTR,UINT);
DLLIMPORT LONG_PTR __stdcall SetWindowLongPtrW(HWND,int,LONG_PTR); DLLIMPORT LONG_PTR __stdcall GetWindowLongPtrW(HWND,int); DLLIMPORT BOOL __stdcall SetProcessDPIAware(); DLLIMPORT UINT __stdcall GetDpiForWindow(HWND);
DLLIMPORT HWND __stdcall GetParent(HWND);
DLLIMPORT BOOL __stdcall EnumWindows(WNDENUMPROC,LPARAM); DLLIMPORT BOOL __stdcall IsWindowVisible(HWND); DLLIMPORT DWORD __stdcall GetWindowThreadProcessId(HWND,DWORD*);

DLLIMPORT HBRUSH __stdcall CreateSolidBrush(COLORREF); DLLIMPORT BOOL __stdcall DeleteObject(HGDIOBJ); DLLIMPORT HGDIOBJ __stdcall SelectObject(HDC,HGDIOBJ);
DLLIMPORT HDC __stdcall CreateCompatibleDC(HDC); DLLIMPORT BOOL __stdcall DeleteDC(HDC); DLLIMPORT HBITMAP __stdcall CreateCompatibleBitmap(HDC,int,int); DLLIMPORT BOOL __stdcall BitBlt(HDC,int,int,int,int,HDC,int,int,DWORD);
DLLIMPORT HFONT __stdcall CreateFontW(int,int,int,int,int,DWORD,DWORD,DWORD,DWORD,DWORD,DWORD,DWORD,DWORD,LPCWSTR);
DLLIMPORT COLORREF __stdcall SetTextColor(HDC,COLORREF); DLLIMPORT int __stdcall SetBkMode(HDC,int); DLLIMPORT HPEN __stdcall CreatePen(int,int,COLORREF);
DLLIMPORT BOOL __stdcall MoveToEx(HDC,int,int,POINT*); DLLIMPORT BOOL __stdcall LineTo(HDC,int,int); DLLIMPORT BOOL __stdcall RoundRect(HDC,int,int,int,int,int,int);
DLLIMPORT int __stdcall ChoosePixelFormat(HDC,const PIXELFORMATDESCRIPTOR*); DLLIMPORT BOOL __stdcall SetPixelFormat(HDC,int,const PIXELFORMATDESCRIPTOR*); DLLIMPORT BOOL __stdcall SwapBuffers(HDC);

DLLIMPORT BOOL __stdcall GetOpenFileNameW(OPENFILENAMEW*);
DLLIMPORT void __stdcall DragAcceptFiles(HWND,BOOL); DLLIMPORT UINT __stdcall DragQueryFileW(HDROP,UINT,LPWSTR,UINT); DLLIMPORT void __stdcall DragFinish(HDROP);
DLLIMPORT PIDLIST_ABSOLUTE __stdcall SHBrowseForFolderW(BROWSEINFOW*); DLLIMPORT BOOL __stdcall SHGetPathFromIDListW(PIDLIST_ABSOLUTE,LPWSTR);
DLLIMPORT HINSTANCE __stdcall ShellExecuteW(HWND,LPCWSTR,LPCWSTR,LPCWSTR,LPCWSTR,int);
DLLIMPORT LONG __stdcall CoInitializeEx(LPVOID,DWORD); DLLIMPORT void __stdcall CoUninitialize(); DLLIMPORT void __stdcall CoTaskMemFree(LPVOID);

DLLIMPORT GpStatus __stdcall GdiplusStartup(ULONG_PTR*,const GdiplusStartupInput*,void*);
DLLIMPORT void __stdcall GdiplusShutdown(ULONG_PTR);
DLLIMPORT GpStatus __stdcall GdipLoadImageFromFile(const WCHAR*,GpImage**); DLLIMPORT GpStatus __stdcall GdipDisposeImage(GpImage*);
DLLIMPORT GpStatus __stdcall GdipGetImageWidth(GpImage*,UINT*); DLLIMPORT GpStatus __stdcall GdipGetImageHeight(GpImage*,UINT*);
DLLIMPORT GpStatus __stdcall GdipCreateFromHDC(HDC,GpGraphics**); DLLIMPORT GpStatus __stdcall GdipDeleteGraphics(GpGraphics*);
DLLIMPORT GpStatus __stdcall GdipDrawImageRectI(GpGraphics*,GpImage*,int,int,int,int);
DLLIMPORT GpStatus __stdcall GdipSetInterpolationMode(GpGraphics*,int);
DLLIMPORT void* __stdcall GetProcAddress(HMODULE,const char*);
DLLIMPORT HGLRC __stdcall wglCreateContext(HDC); DLLIMPORT BOOL __stdcall wglDeleteContext(HGLRC); DLLIMPORT BOOL __stdcall wglMakeCurrent(HDC,HGLRC); DLLIMPORT void* __stdcall wglGetProcAddress(const char*);
DLLIMPORT void __stdcall glClearColor(GLfloat,GLfloat,GLfloat,GLfloat); DLLIMPORT void __stdcall glClear(GLenum); DLLIMPORT void __stdcall glViewport(GLint,GLint,GLsizei,GLsizei); DLLIMPORT void __stdcall glBegin(GLenum); DLLIMPORT void __stdcall glEnd(); DLLIMPORT void __stdcall glVertex2f(GLfloat,GLfloat); DLLIMPORT void __stdcall glTexParameteri(GLenum,GLenum,GLint); DLLIMPORT void __stdcall glBindTexture(GLenum,GLuint); DLLIMPORT void __stdcall glGenTextures(GLsizei,GLuint*); DLLIMPORT void __stdcall glDeleteTextures(GLsizei,const GLuint*); DLLIMPORT void __stdcall glEnable(GLenum); DLLIMPORT void __stdcall glDisable(GLenum); DLLIMPORT void __stdcall glTexImage2D(GLenum,GLint,GLint,GLsizei,GLsizei,GLint,GLenum,GLenum,const void*);

// GetDC / ReleaseDC are USER32 exports. Keep them dynamically bound to USER32 instead of
// allowing a freestanding linker/import-library order to accidentally bind them to GDI32.
typedef HDC (__stdcall *PFN_REX_GETDC)(HWND);
typedef int (__stdcall *PFN_REX_RELEASEDC)(HWND,HDC);
static HDC rexUserGetDC(HWND h){static PFN_REX_GETDC fn=0;if(!fn){HMODULE u=(HMODULE)GetModuleHandleW(L"user32.dll");fn=u?(PFN_REX_GETDC)GetProcAddress(u,"GetDC"):0;}return fn?fn(h):0;}
static int rexUserReleaseDC(HWND h,HDC dc){static PFN_REX_RELEASEDC fn=0;if(!fn){HMODULE u=(HMODULE)GetModuleHandleW(L"user32.dll");fn=u?(PFN_REX_RELEASEDC)GetProcAddress(u,"ReleaseDC"):0;}return fn?fn(h,dc):0;}

// ---- constants -------------------------------------------------------------
#define TRUE 1
#define FALSE 0
#define NULL 0
#define INVALID_HANDLE_VALUE ((HANDLE)(LONG_PTR)-1)
#define MAX_PATHX 2048
#define CP_UTF8 65001
#define INFINITE 0xFFFFFFFFu
#define FILE_ATTRIBUTE_DIRECTORY 0x10
#define FILE_ATTRIBUTE_NORMAL 0x80
#define GENERIC_READ 0x80000000u
#define GENERIC_WRITE 0x40000000u
#define FILE_SHARE_READ 0x00000001u
#define FILE_SHARE_WRITE 0x00000002u
#define OPEN_EXISTING 3u
#define CREATE_ALWAYS 2u
#define OPEN_ALWAYS 4u
#define WM_TIMER 0x0113
#define WM_RBUTTONDOWN 0x0204
#define WM_RBUTTONUP 0x0205
#define WM_MOUSEWHEEL 0x020A
#define BI_RGB 0u
#define DIB_RGB_COLORS 0u
#define ImageLockModeRead 1u
#define PixelFormat32bppARGB 0x26200Au
#define HANDLE_FLAG_INHERIT 1
#define STARTF_USESTDHANDLES 0x100
#define CREATE_NO_WINDOW 0x08000000
#define STILL_ACTIVE 259u
#define SYNCHRONIZE 0x00100000u
#define MOVEFILE_REPLACE_EXISTING 0x00000001u
#define MOVEFILE_WRITE_THROUGH 0x00000008u
#define SW_HIDE 0
#define SW_SHOW 5
#define IDC_ARROW ((LPCWSTR)32512)
#define COLOR_WINDOW 5
#define WM_CREATE 0x0001
#define WM_DESTROY 0x0002
#define WM_SIZE 0x0005
#define WM_PAINT 0x000F
#define WM_ERASEBKGND 0x0014
#define WM_CLOSE 0x0010
#define WM_COMMAND 0x0111
#define WM_NOTIFY 0x004E
#define WM_DRAWITEM 0x002B
#define WM_CTLCOLORSTATIC 0x0138
#define WM_CTLCOLOREDIT 0x0133
#define WM_DROPFILES 0x0233
#define WM_LBUTTONDOWN 0x0201
#define WM_LBUTTONUP 0x0202
#define WM_MOUSEMOVE 0x0200
#define WM_MOUSEWHEEL 0x020A
#define WM_KEYDOWN 0x0100
#define WM_KEYUP 0x0101
#define WM_CHAR 0x0102
#define VK_ESCAPE 0x1B
#define VK_BACK 0x08
#define WM_GETMINMAXINFO 0x0024
#define WM_APP 0x8000
#define WM_USER 0x0400
#define BN_CLICKED 0
#define EN_CHANGE 0x0300
#define EM_SETCUEBANNER 0x1501
#define VK_DELETE 0x2E
#define CS_OWNDC 0x0020
#define PFD_DOUBLEBUFFER 0x00000001
#define PFD_DRAW_TO_WINDOW 0x00000004
#define PFD_SUPPORT_OPENGL 0x00000020
#define PFD_TYPE_RGBA 0
#define PFD_MAIN_PLANE 0
#define GL_COLOR_BUFFER_BIT 0x00004000
#define GL_TEXTURE_2D 0x0DE1
#define GL_TEXTURE_MIN_FILTER 0x2801
#define GL_TEXTURE_MAG_FILTER 0x2800
#define GL_TEXTURE_WRAP_S 0x2802
#define GL_TEXTURE_WRAP_T 0x2803
#define GL_NEAREST 0x2600
#define GL_CLAMP_TO_EDGE 0x812F
#define GL_RGBA 0x1908
#define GL_RGBA8 0x8058
#define GL_UNSIGNED_BYTE 0x1401
#define GL_VERTEX_SHADER 0x8B31
#define GL_FRAGMENT_SHADER 0x8B30
#define GL_COMPILE_STATUS 0x8B81
#define GL_LINK_STATUS 0x8B82
#define GL_QUADS 0x0007
#define MK_CONTROL 0x0008
#define WS_OVERLAPPEDWINDOW 0x00CF0000L
#define WS_VISIBLE 0x10000000L
#define WS_CHILD 0x40000000L
#define WS_CLIPCHILDREN 0x02000000L
#define WS_CLIPSIBLINGS 0x04000000L
#define WS_TABSTOP 0x00010000L
#define WS_BORDER 0x00800000L
#define WS_EX_CLIENTEDGE 0x00000200L
#define WS_EX_ACCEPTFILES 0x00000010L
#define BS_OWNERDRAW 0x0000000BL
#define ES_AUTOHSCROLL 0x0080L
#define LVS_REPORT 0x0001
#define LVS_SINGLESEL 0x0004
#define LVS_SHOWSELALWAYS 0x0008
#define LVS_NOSORTHEADER 0x8000
#define LVS_EX_FULLROWSELECT 0x20
#define LVS_EX_DOUBLEBUFFER 0x10000
#define LVM_FIRST 0x1000
#define LVM_SETBKCOLOR (LVM_FIRST+1)
#define LVM_DELETEITEM (LVM_FIRST+8)
#define LVM_DELETEALLITEMS (LVM_FIRST+9)
#define LVM_GETNEXTITEM (LVM_FIRST+12)
#define LVM_GETITEMCOUNT (LVM_FIRST+4)
#define LVM_SETCOLUMNWIDTH (LVM_FIRST+30)
#define LVM_SETTEXTCOLOR (LVM_FIRST+36)
#define LVM_SETTEXTBKCOLOR (LVM_FIRST+38)
#define LVM_SETEXTENDEDLISTVIEWSTYLE (LVM_FIRST+54)
#define LVM_GETITEMW (LVM_FIRST+75)
#define LVM_INSERTITEMW (LVM_FIRST+77)
#define LVM_INSERTCOLUMNW (LVM_FIRST+97)
#define LVM_SETITEMTEXTW (LVM_FIRST+116)
#define LVIF_TEXT 0x0001
#define LVIF_PARAM 0x0004
#define LVNI_SELECTED 0x0002
#define LVCF_FMT 0x0001
#define LVCF_WIDTH 0x0002
#define LVCF_TEXT 0x0004
#define LVCFMT_LEFT 0
#define LVN_FIRST (-100)
#define LVN_ITEMCHANGED (LVN_FIRST-1)
#define NM_DBLCLK (-3)
#define PBS_SMOOTH 1
#define PBM_SETPOS (WM_USER+2)
#define PBM_SETRANGE32 (WM_USER+6)
#define PBM_SETSTATE (WM_USER+16)
#define PBST_NORMAL 1
#define OFN_EXPLORER 0x00080000
#define OFN_ALLOWMULTISELECT 0x00000200
#define OFN_FILEMUSTEXIST 0x00001000
#define OFN_PATHMUSTEXIST 0x00000800
#define OFN_NOCHANGEDIR 0x00000008
#define BIF_RETURNONLYFSDIRS 0x0001
#define BIF_NEWDIALOGSTYLE 0x0040
#define BIF_USENEWUI (BIF_NEWDIALOGSTYLE|0x0010)
#define COINIT_APARTMENTTHREADED 0x2
#define DT_LEFT 0x0000
#define DT_CENTER 0x0001
#define DT_RIGHT 0x0002
#define DT_VCENTER 0x0004
#define DT_SINGLELINE 0x0020
#define DT_WORDBREAK 0x0010
#define DT_END_ELLIPSIS 0x8000
#define DT_NOPREFIX 0x0800
#define TRANSPARENT 1
#define PS_SOLID 0
#define PS_DASH 1
#define FW_NORMAL 400
#define FW_SEMIBOLD 600
#define FW_BOLD 700
#define DEFAULT_CHARSET 1
#define OUT_DEFAULT_PRECIS 0
#define CLIP_DEFAULT_PRECIS 0
#define CLEARTYPE_QUALITY 5
#define DEFAULT_PITCH 0
#define FF_DONTCARE 0
#define GWL_USERDATA (-21)
#define GWLP_USERDATA (-21)
#define ODS_SELECTED 0x0001
#define ODS_DISABLED 0x0004
#define MB_OK 0
#define MB_ICONERROR 0x10
#define MB_ICONINFORMATION 0x40
#define MB_YESNO 0x4
#define IDYES 6
#define ICC_LISTVIEW_CLASSES 0x1
#define ICC_PROGRESS_CLASS 0x20
#define SRCCOPY 0x00CC0020
#define CREATE_NO_WINDOW 0x08000000

#define ID_NAV_RENDER 100
#define ID_NAV_PREVIEWS 101
#define ID_NAV_PREFS 102
#define ID_NAV_EDITOR 103
#define ID_DROPZONE 110
#define ID_RENDER_LIST 111
#define ID_START 112
#define ID_REMOVE 113
#define ID_PREVIEW_SEARCH 201
#define ID_PREVIEW_TOGGLE 202
#define ID_PREVIEW_LIST 203
#define ID_PREF_PATH 301
#define ID_PREF_BROWSE 302
#define ID_PREF_CLEAR 303
#define ID_EDITOR_MAIN 401
#define ID_EDITOR_VOXELS 402

#define MSG_PROGRESS (WM_APP+1)
#define MSG_JOB_DONE (WM_APP+2)
#define MSG_ALL_DONE (WM_APP+3)
#define MSG_RESCAN_PREVIEWS (WM_APP+4)
#define MSG_UPDATER_REFRESH (WM_APP+20)
#define MSG_UPDATER_INIT (WM_APP+21)

static COLORREF RGBX(BYTE r,BYTE g,BYTE b){ return (COLORREF)(r | ((DWORD)g<<8) | ((DWORD)b<<16)); }
static int LO16(LPARAM v){ return (int)(short)(v & 0xffff); }
static int HI16(LPARAM v){ return (int)(short)((v>>16)&0xffff); }
static int LOWORDX(WPARAM v){ return (int)(v & 0xffff); }
static int HIWORDX(WPARAM v){ return (int)((v>>16)&0xffff); }

// ---- tiny freestanding helpers --------------------------------------------
extern "C" int _fltused=0;

typedef GpStatus (__stdcall *PFN_GdipBitmapLockBits)(GpImage*,const GpRect*,UINT,int,GpBitmapData*);
typedef GpStatus (__stdcall *PFN_GdipBitmapUnlockBits)(GpImage*,GpBitmapData*);
typedef int (__stdcall *PFN_StretchDIBits)(HDC,int,int,int,int,int,int,int,int,const void*,const BITMAPINFO*,UINT,DWORD);
static PFN_GdipBitmapLockBits pGdipBitmapLockBits=0;
static PFN_GdipBitmapUnlockBits pGdipBitmapUnlockBits=0;
static PFN_StretchDIBits pStretchDIBits=0;
static BOOL resolveRuntimePreviewApis(){
    if(pGdipBitmapLockBits&&pGdipBitmapUnlockBits&&pStretchDIBits)return TRUE;
    HMODULE gp=(HMODULE)GetModuleHandleW(L"gdiplus.dll");
    HMODULE gd=(HMODULE)GetModuleHandleW(L"gdi32.dll");
    if(!gp||!gd)return FALSE;
    pGdipBitmapLockBits=(PFN_GdipBitmapLockBits)GetProcAddress(gp,"GdipBitmapLockBits");
    pGdipBitmapUnlockBits=(PFN_GdipBitmapUnlockBits)GetProcAddress(gp,"GdipBitmapUnlockBits");
    pStretchDIBits=(PFN_StretchDIBits)GetProcAddress(gd,"StretchDIBits");
    return pGdipBitmapLockBits&&pGdipBitmapUnlockBits&&pStretchDIBits;
}
extern "C" void* memset(void* dst,int c,SIZE_T n){ BYTE* p=(BYTE*)dst; while(n--) *p++=(BYTE)c; return dst; }
extern "C" void* memcpy(void* dst,const void* src,SIZE_T n){ BYTE* d=(BYTE*)dst; const BYTE* s=(const BYTE*)src; while(n--) *d++=*s++; return dst; }
static int wlen(const WCHAR* s){ int n=0; if(!s) return 0; while(s[n]) n++; return n; }
static int alen(const char* s){ int n=0; if(!s) return 0; while(s[n]) n++; return n; }
static void wcpy(WCHAR* d,const WCHAR* s,int cap){ if(cap<=0)return; int i=0; if(s) for(;i<cap-1 && s[i];i++) d[i]=s[i]; d[i]=0; }
static void wcat(WCHAR* d,const WCHAR* s,int cap){ int n=wlen(d),i=0; if(!s)return; while(n<cap-1 && s[i]) d[n++]=s[i++]; d[n]=0; }
static int weqci(WCHAR a,WCHAR b){ if(a>='A'&&a<='Z')a+=32; if(b>='A'&&b<='Z')b+=32; return a==b; }
static int wcmpci(const WCHAR* a,const WCHAR* b){ int i=0;for(;;i++){WCHAR x=a?a[i]:0,y=b?b[i]:0;if(x>='A'&&x<='Z')x+=32;if(y>='A'&&y<='Z')y+=32;if(x<y)return -1;if(x>y)return 1;if(!x)return 0;}}
static BOOL wcontainsci(const WCHAR* hay,const WCHAR* needle){ if(!needle||!needle[0])return TRUE; int hn=wlen(hay),nn=wlen(needle); for(int i=0;i+nn<=hn;i++){ int j=0; for(;j<nn;j++) if(!weqci(hay[i+j],needle[j]))break; if(j==nn)return TRUE; } return FALSE; }
static BOOL acontainsci(const char* h,const char* n){ if(!n||!n[0])return TRUE; int hl=alen(h),nl=alen(n); for(int i=0;i+nl<=hl;i++){ int j=0; for(;j<nl;j++){ char a=h[i+j],b=n[j]; if(a>='A'&&a<='Z')a+=32;if(b>='A'&&b<='Z')b+=32;if(a!=b)break;} if(j==nl)return TRUE;} return FALSE; }
static WCHAR* wlast(WCHAR* s,WCHAR c){ WCHAR* r=0; for(int i=0;s&&s[i];i++)if(s[i]==c)r=s+i;return r; }
static const WCHAR* wlastc(const WCHAR* s,WCHAR c){ const WCHAR* r=0; for(int i=0;s&&s[i];i++)if(s[i]==c)r=s+i;return r; }
static void wupper(WCHAR* s){ for(int i=0;s&&s[i];i++) if(s[i]>='a'&&s[i]<='z')s[i]-=32; }
static int mini(int a,int b){return a<b?a:b;} static int maxi(int a,int b){return a>b?a:b;}
static int absi(int x){return x<0?-x:x;}
static int parsePercent(const char* s){ for(int i=0;s&&s[i];i++){ if(s[i]>='0'&&s[i]<='9'){ int v=0,j=i; while(s[j]>='0'&&s[j]<='9'&&v<1000){v=v*10+(s[j]-'0');j++;} while(s[j]==' ')j++; if(s[j]=='%' && v>=0 && v<=100)return v; i=j; }} return -1; }
static int parseIntA(const char* s){ int v=0; BOOL neg=FALSE; if(!s)return 0; if(*s=='-'){neg=TRUE;s++;} while(*s>='0'&&*s<='9'){v=v*10+(*s-'0');s++;} return neg?-v:v; }
static void intToW(int v,WCHAR* out,int cap){ if(cap<2)return; WCHAR tmp[32]; int n=0; if(v==0)tmp[n++]='0'; else { BOOL neg=v<0; if(neg)v=-v; while(v&&n<30){tmp[n++]=(WCHAR)('0'+v%10);v/=10;} if(neg)tmp[n++]='-'; } int j=0; while(n>0&&j<cap-1)out[j++]=tmp[--n];out[j]=0; }
static void joinPath(WCHAR* out,int cap,const WCHAR* a,const WCHAR* b){ wcpy(out,a,cap); int n=wlen(out); if(n && out[n-1]!='\\' && out[n-1]!='/')wcat(out,L"\\",cap); wcat(out,b,cap); }
static BOOL pathExists(const WCHAR* p){ DWORD a=GetFileAttributesW(p); return a!=0xFFFFFFFFu; }
static BOOL isDir(const WCHAR* p){ DWORD a=GetFileAttributesW(p); return a!=0xFFFFFFFFu && (a&FILE_ATTRIBUTE_DIRECTORY); }
static void ensureDirRecursive(const WCHAR* path){ WCHAR tmp[MAX_PATHX];wcpy(tmp,path,MAX_PATHX); for(int i=0;tmp[i];i++){ if((tmp[i]=='\\'||tmp[i]=='/') && i>2){ WCHAR old=tmp[i];tmp[i]=0;CreateDirectoryW(tmp,0);tmp[i]=old;}} CreateDirectoryW(tmp,0); }
static BOOL copyDirectoryTree(const WCHAR* src,const WCHAR* dst){
    if(!isDir(src))return FALSE;ensureDirRecursive(dst);WCHAR pattern[MAX_PATHX];joinPath(pattern,MAX_PATHX,src,L"*");WIN32_FIND_DATAW fd;HANDLE h=FindFirstFileW(pattern,&fd);if(h==INVALID_HANDLE_VALUE)return FALSE;BOOL ok=TRUE;do{
        if((fd.cFileName[0]=='.'&&!fd.cFileName[1])||(fd.cFileName[0]=='.'&&fd.cFileName[1]=='.'&&!fd.cFileName[2]))continue;
        WCHAR a[MAX_PATHX],b[MAX_PATHX];joinPath(a,MAX_PATHX,src,fd.cFileName);joinPath(b,MAX_PATHX,dst,fd.cFileName);
        if(fd.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY){if(!copyDirectoryTree(a,b))ok=FALSE;}else{if(!CopyFileW(a,b,FALSE))ok=FALSE;}
    }while(FindNextFileW(h,&fd));FindClose(h);return ok;
}
static BOOL fileTimeNewer(DWORD aHigh,DWORD aLow,DWORD bHigh,DWORD bLow){
    return aHigh>bHigh||(aHigh==bHigh&&aLow>bLow);
}
static void findNewestEditorExeRecursive(const WCHAR* dir,WCHAR* bestExe,WCHAR* bestDir,DWORD* bestHigh,DWORD* bestLow,BOOL* haveBest,int depth){
    if(depth>12||!isDir(dir))return;
    WCHAR pattern[MAX_PATHX];joinPath(pattern,MAX_PATHX,dir,L"*");WIN32_FIND_DATAW fd;HANDLE h=FindFirstFileW(pattern,&fd);if(h==INVALID_HANDLE_VALUE)return;
    do{
        if((fd.cFileName[0]=='.'&&!fd.cFileName[1])||(fd.cFileName[0]=='.'&&fd.cFileName[1]=='.'&&!fd.cFileName[2]))continue;
        WCHAR full[MAX_PATHX];joinPath(full,MAX_PATHX,dir,fd.cFileName);
        if(fd.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY){
            // obj never contains a runnable editor and can contain huge intermediate trees.
            if(wcmpci(fd.cFileName,L"obj")!=0)findNewestEditorExeRecursive(full,bestExe,bestDir,bestHigh,bestLow,haveBest,depth+1);
        }else if(wcmpci(fd.cFileName,L"Rain_Editor_Xtreme.exe")==0){
            if(!*haveBest||fileTimeNewer(fd.ftLastWriteTimeHigh,fd.ftLastWriteTimeLow,*bestHigh,*bestLow)){wcpy(bestExe,full,MAX_PATHX);wcpy(bestDir,dir,MAX_PATHX);*bestHigh=fd.ftLastWriteTimeHigh;*bestLow=fd.ftLastWriteTimeLow;*haveBest=TRUE;}
        }
    }while(FindNextFileW(h,&fd));FindClose(h);
}
static BOOL looksLikeRexRoot(const WCHAR* root){
    WCHAR editor[MAX_PATHX],exporter[MAX_PATHX],build[MAX_PATHX];joinPath(editor,MAX_PATHX,root,L"Editor");joinPath(exporter,MAX_PATHX,root,L"Exporter");joinPath(build,MAX_PATHX,root,L"BuildStudioCore.bat");
    return isDir(editor)&&(isDir(exporter)||pathExists(build));
}
static void resolveRexRoot(const WCHAR* startDir,WCHAR* outRoot,int cap){
    WCHAR cur[MAX_PATHX];wcpy(cur,startDir,MAX_PATHX);
    for(int i=0;i<10&&cur[0];i++){
        if(looksLikeRexRoot(cur)){wcpy(outRoot,cur,cap);return;}
        WCHAR* slash=wlast(cur,'\\');if(!slash)slash=wlast(cur,'/');if(!slash)break;
        // Do not trim a drive root such as C:\.
        if(slash==cur+2&&cur[1]==':')break;*slash=0;
    }
    wcpy(outRoot,startDir,cap);
}
static BOOL findEditorRuntime(const WCHAR* appDir,WCHAR* outExe,int cap){
    WCHAR expected[MAX_PATHX];joinPath(expected,MAX_PATHX,appDir,L"Editor\\bin-imgui\\Rain_Editor_Xtreme.exe");
    if(pathExists(expected)){wcpy(outExe,expected,cap);return TRUE;}
    outExe[0]=0;return FALSE;
}
// Source detection belongs to the Studio's Editor button, not to an EXE or launch BAT.
// Ignore generated build folders so the installed binary release does not rebuild
// forever because an obj/ directory was left behind.
static BOOL editorSourceInDirectory(const WCHAR* dir,int depth){
    if(depth>12||!isDir(dir))return FALSE;
    WCHAR glob[MAX_PATHX];joinPath(glob,MAX_PATHX,dir,L"*");
    WIN32_FIND_DATAW fd;HANDLE h=FindFirstFileW(glob,&fd);
    if(h==INVALID_HANDLE_VALUE)return FALSE;
    BOOL found=FALSE;
    do{
        if((fd.cFileName[0]=='.'&&!fd.cFileName[1])||
           (fd.cFileName[0]=='.'&&fd.cFileName[1]=='.'&&!fd.cFileName[2]))continue;
        if(fd.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY){
            if(wcmpci(fd.cFileName,L"obj")==0||wcmpci(fd.cFileName,L"bin")==0||
               wcmpci(fd.cFileName,L"bin-imgui")==0||wcmpci(fd.cFileName,L".git")==0)continue;
            WCHAR next[MAX_PATHX];joinPath(next,MAX_PATHX,dir,fd.cFileName);
            if(editorSourceInDirectory(next,depth+1)){found=TRUE;break;}
        }else{
            int n=wlen(fd.cFileName);
            if(n>=3&&weqci(fd.cFileName[n-3],'.')&&
               weqci(fd.cFileName[n-2],'c')&&weqci(fd.cFileName[n-1],'s')){found=TRUE;break;}
        }
    }while(FindNextFileW(h,&fd));
    FindClose(h);return found;
}
static BOOL hasEditorSource(const WCHAR* appDir){
    WCHAR dir[MAX_PATHX];joinPath(dir,MAX_PATHX,appDir,L"Editor\\Source");
    if(editorSourceInDirectory(dir,0))return TRUE;
    joinPath(dir,MAX_PATHX,appDir,L"Editor\\ImGui");
    return editorSourceInDirectory(dir,0);
}
static BOOL isRealEditorExecutable(const WCHAR* exe){
    WIN32_FIND_DATAW fd;HANDLE h=FindFirstFileW(exe,&fd);
    if(h==INVALID_HANDLE_VALUE)return FALSE;
    FindClose(h);
    // A previous experimental release shipped a ~4 KB bootstrap instead of
    // the real .NET apphost; it depended on deleted launcher BAT files.
    return !(fd.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY)&&
           (fd.nFileSizeHigh!=0||fd.nFileSizeLow>=20000);
}
static void getStemRegion(const WCHAR* path,WCHAR* stem,int stemCap,WCHAR* region,int regionCap){ const WCHAR* name=wlastc(path,'\\'); if(!name)name=wlastc(path,'/'); name=name?name+1:path; wcpy(stem,name,stemCap); WCHAR* dot=wlast(stem,'.'); if(dot)*dot=0; int i=0; while(stem[i] && stem[i]!='_' && i<regionCap-1){region[i]=stem[i];i++;} region[i]=0; if(i==0)wcpy(region,L"OTHER",regionCap); wupper(region); }
static BOOL endsTxt(const WCHAR* p){ int n=wlen(p); return n>=4 && p[n-4]=='.' && weqci(p[n-3],'t')&&weqci(p[n-2],'x')&&weqci(p[n-1],'t'); }
static void quoteArg(WCHAR* out,int cap,const WCHAR* s){ wcat(out,L"\"",cap); for(int i=0;s&&s[i];i++){ if(s[i]=='\"')wcat(out,L"\\\"",cap); else { WCHAR t[2]={s[i],0};wcat(out,t,cap);} } wcat(out,L"\"",cap); }
static void utf8ToW(const char* s,WCHAR* out,int cap){ if(!s){out[0]=0;return;} int n=MultiByteToWideChar(CP_UTF8,0,s,-1,out,cap); if(!n){ int i=0;while(i<cap-1&&s[i]){out[i]=(BYTE)s[i];i++;}out[i]=0;} }


// ---- global state ----------------------------------------------------------
struct RoomJob {
    WCHAR path[MAX_PATHX],stem[260],region[32],output[MAX_PATHX],status[96],logPath[MAX_PATHX];
    DWORD elapsedMs;
    HANDLE process;
    int stepProgress,roomProgress;
};
static void formatElapsed(const RoomJob* j,WCHAR* out,int cap){
    if(!j||!j->elapsedMs){wcpy(out,L"--",cap);return;}
    DWORD sec=j->elapsedMs/1000, h=sec/3600, m=(sec%3600)/60, ss=sec%60;
    WCHAR a[32],b[32],c[32]; intToW((int)h,a,32);intToW((int)m,b,32);intToW((int)ss,c,32);
    out[0]=0; if(h<10)wcat(out,L"0",cap);wcat(out,a,cap);wcat(out,L":",cap);if(m<10)wcat(out,L"0",cap);wcat(out,b,cap);wcat(out,L":",cap);if(ss<10)wcat(out,L"0",cap);wcat(out,c,cap);
}

struct PreviewItem { WCHAR room[260],region[32],dir[MAX_PATHX]; };
struct ProgressPayload { int step,overall,job; WCHAR status[256]; };
static RoomJob g_jobs[512]; static int g_jobCount=0; static BOOL g_rendering=FALSE;
static PreviewItem g_previews[512]; static int g_previewCount=0; static int g_filteredMap[512]; static int g_filteredCount=0;
static WCHAR g_selfExe[MAX_PATHX],g_appDir[MAX_PATHX],g_exporterRoot[MAX_PATHX],g_settingsPath[MAX_PATHX],g_voxelsFolder[MAX_PATHX];
static WCHAR g_status[256]=L"Ready"; static WCHAR g_stepDetail[256]=L""; static int g_stepProgress=0,g_roomProgress=0,g_overallProgress=0,g_stepCurrent=0,g_stepTotal=0,g_currentJob=-1;
static int g_page=3; // Editor only on startup; Render/Previews/Preferences hidden below (unfinished, code kept)
static BOOL g_preRender=TRUE; static WCHAR g_previewFilter[256]=L"";
static int g_selectedJob=-1,g_selectedPreview=-1,g_queueScroll=0,g_previewScroll=0;
static int g_uiHover=0,g_uiPressed=0; static BOOL g_searchActive=FALSE;
static HWND g_main=0,g_previewCanvas=0;
static HFONT g_font10=0,g_font11=0,g_font13=0,g_font18=0,g_font28=0;
static HBRUSH g_brushBg=0,g_brushPanel=0,g_brushEdit=0;
static HDC g_mainBackDC=0; static HBITMAP g_mainBackBitmap=0; static HGDIOBJ g_mainBackOldBitmap=0; static int g_mainBackW=0,g_mainBackH=0;
static BOOL g_fileDialogOpen=FALSE;
static BOOL g_voxelWorldWipPopup=FALSE;

// ---- Main Editor startup loading -------------------------------------------
enum EditorLoadState { EDITOR_LOAD_IDLE=0, EDITOR_LOAD_BUILDING=1, EDITOR_LOAD_STARTING=2, EDITOR_LOAD_WAIT_WINDOW=3, EDITOR_LOAD_DEPENDENCIES=4 };
static int g_editorLoadState=EDITOR_LOAD_IDLE;
static int g_editorLoadProgress=0;
static int g_editorLoadTicks=0;
static WCHAR g_editorLoadStatus[256]=L"";
static HANDLE g_editorBuildProcess=0;
static HANDLE g_editorDependencyProcess=0;
static WCHAR g_editorDependencyResult[MAX_PATHX]=L"";
static WCHAR g_editorDependencyLog[MAX_PATHX]=L"";
static BOOL g_editorNeedsBuild=FALSE;
static HANDLE g_editorProcess=0;
static DWORD g_editorPid=0;
static BOOL g_editorWindowSeen=FALSE;

// ---- StudioCore integrated GitHub updater ---------------------------------
// REXStudioCore.exe is the only Studio executable. It owns detection, UI,
// download and staging. Applying an update is delegated only to a temporary BAT
// in the updater AppData folder because Windows cannot replace a running EXE.
// The BAT waits for this Core PID to exit, force-overlays the staged tree
// including the prebuilt StudioCore shipped by the update, then restarts the
// same executable path. No compiler/toolchain is required on the user machine.
// There is no second Studio/updater executable and no --apply-update mode.
enum UpdaterState { UPDATER_IDLE=0, UPDATER_NEED_REPO=1, UPDATER_CHECKING=2, UPDATER_AVAILABLE=3, UPDATER_DOWNLOADING=4, UPDATER_ERROR=5 };
static int g_updaterState=UPDATER_IDLE;
static int g_updaterProgress=0;
static int g_updaterStageAttempt=0;
static WCHAR g_updaterStatus[256]=L"";
static WCHAR g_updaterError[512]=L"";
static WCHAR g_updaterRepo[1024]=L"";
static WCHAR g_updaterRepoEdit[1024]=L"";
static WCHAR g_updaterInstalledCommit[96]=L"";
static WCHAR g_updaterRemoteCommit[96]=L""; // latest published Release tag
static WCHAR g_updaterRemoteAsset[260]=L""; // selected Release ZIP asset
static WCHAR g_updaterRoot[MAX_PATHX]=L"";
static WCHAR g_updaterRepoFile[MAX_PATHX]=L"";
static WCHAR g_updaterCommitFile[MAX_PATHX]=L"";
static WCHAR g_updaterApplyErrorFile[MAX_PATHX]=L"";
static WCHAR g_updaterStage[MAX_PATHX]=L"";
static WCHAR g_updaterPayload[MAX_PATHX]=L"";
static HANDLE g_updaterCheckProcess=0;
static HANDLE g_updaterDownloadProcess=0;
static WCHAR g_updaterCheckLog[MAX_PATHX]=L"";
static WCHAR g_updaterDownloadLog[MAX_PATHX]=L"";
static DWORD g_updaterApplyWin32Error=0;
static BOOL g_updaterRepoEditing=FALSE;
static const WCHAR* g_defaultRepo=L""; // beta: updater endpoint intentionally unset
static BOOL g_welcomeShown=FALSE;
static int g_renderIndex=0; // next queue item that has not been started yet
static int g_activeRenders=0,g_renderCompleted=0,g_simultaneousRoomRenderThreads=1,g_maxRoomRenderThreads=1;
static BOOL g_renderHadFailure=FALSE;
static WCHAR g_renderLogPath[MAX_PATHX]; // legacy single-render log path (kept for compatibility)
static WCHAR g_startupLogPath[MAX_PATHX];
static ULONG_PTR g_gdiplusToken=0; static GpImage* g_previewFinal=0; static GpImage* g_previewLayers[30]; static int g_previewLayerCount=0;
static GpImage* g_runtimeDepth[30]; static GpBitmapData g_runtimeDepthBits[30]; static BOOL g_runtimeDepthLocked[30];
static GpImage* g_runtimeSurface=0; static GpBitmapData g_runtimeSurfaceBits; static BOOL g_runtimeSurfaceLocked=FALSE;
static GpImage* g_runtimePalette=0; static GpBitmapData g_runtimePaletteBits; static BOOL g_runtimePaletteLocked=FALSE; static int g_runtimePaletteIndex=0;
static BYTE* g_runtimeVolume=0; static int g_runtimeW=0,g_runtimeH=0,g_runtimeOX=0,g_runtimeOY=0; static BOOL g_runtimePreviewReady=FALSE;
// GPU preview workspace (OpenGL compatibility context + GLSL raymarch).
typedef GLuint (__stdcall *PFNGLCREATESHADERPROC)(GLenum);
typedef void (__stdcall *PFNGLSHADERSOURCEPROC)(GLuint,GLsizei,const GLchar* const*,const GLint*);
typedef void (__stdcall *PFNGLCOMPILESHADERPROC)(GLuint);
typedef void (__stdcall *PFNGLGETSHADERIVPROC)(GLuint,GLenum,GLint*);
typedef void (__stdcall *PFNGLGETSHADERINFOLOGPROC)(GLuint,GLsizei,GLsizei*,GLchar*);
typedef GLuint (__stdcall *PFNGLCREATEPROGRAMPROC)();
typedef void (__stdcall *PFNGLATTACHSHADERPROC)(GLuint,GLuint);
typedef void (__stdcall *PFNGLLINKPROGRAMPROC)(GLuint);
typedef void (__stdcall *PFNGLGETPROGRAMIVPROC)(GLuint,GLenum,GLint*);
typedef void (__stdcall *PFNGLGETPROGRAMINFOLOGPROC)(GLuint,GLsizei,GLsizei*,GLchar*);
typedef void (__stdcall *PFNGLUSEPROGRAMPROC)(GLuint);
typedef GLint (__stdcall *PFNGLGETUNIFORMLOCATIONPROC)(GLuint,const GLchar*);
typedef void (__stdcall *PFNGLUNIFORM1IPROC)(GLint,GLint);
typedef void (__stdcall *PFNGLUNIFORM1FPROC)(GLint,GLfloat);
typedef void (__stdcall *PFNGLUNIFORM2FPROC)(GLint,GLfloat,GLfloat);
typedef void (__stdcall *PFNGLUNIFORM3FPROC)(GLint,GLfloat,GLfloat,GLfloat);
typedef void (__stdcall *PFNGLDELETESHADERPROC)(GLuint);
typedef void (__stdcall *PFNGLDELETEPROGRAMPROC)(GLuint);
static PFNGLCREATESHADERPROC pglCreateShader=0; static PFNGLSHADERSOURCEPROC pglShaderSource=0; static PFNGLCOMPILESHADERPROC pglCompileShader=0; static PFNGLGETSHADERIVPROC pglGetShaderiv=0; static PFNGLGETSHADERINFOLOGPROC pglGetShaderInfoLog=0;
static PFNGLCREATEPROGRAMPROC pglCreateProgram=0; static PFNGLATTACHSHADERPROC pglAttachShader=0; static PFNGLLINKPROGRAMPROC pglLinkProgram=0; static PFNGLGETPROGRAMIVPROC pglGetProgramiv=0; static PFNGLGETPROGRAMINFOLOGPROC pglGetProgramInfoLog=0; static PFNGLUSEPROGRAMPROC pglUseProgram=0;
static PFNGLGETUNIFORMLOCATIONPROC pglGetUniformLocation=0; static PFNGLUNIFORM1IPROC pglUniform1i=0; static PFNGLUNIFORM1FPROC pglUniform1f=0; static PFNGLUNIFORM2FPROC pglUniform2f=0; static PFNGLUNIFORM3FPROC pglUniform3f=0; static PFNGLDELETESHADERPROC pglDeleteShader=0; static PFNGLDELETEPROGRAMPROC pglDeleteProgram=0;
static HDC g_glDC=0; static HGLRC g_glRC=0; static HWND g_glWnd=0; static GLuint g_glProgram=0,g_glVolumeTex=0; static BOOL g_glReady=FALSE,g_glVolumeDirty=TRUE; static int g_glAtlasW=0,g_glAtlasH=0;

static float g_previewCamX=0.0f,g_previewCamY=0.0f,g_previewCamZ=-900.0f;
static const float g_previewFocalDepth=900.0f;
static DWORD* g_previewFrame=0; static SIZE_T g_previewFrameCapacity=0; static int g_previewFrameW=0,g_previewFrameH=0;
static float g_previewZoom=1.0f;
static float g_previewRotX=0.0f,g_previewRotY=0.0f,g_previewRotZ=0.0f;
static int g_panX=0,g_panY=0; static BOOL g_draggingPreview=FALSE; static POINT g_dragLast;
static BOOL g_rotationGizmoVisible=FALSE,g_rotatingGizmo=FALSE; static int g_gizmoX=0,g_gizmoY=0,g_gizmoAxis=0;

// REX default UI palette: Purple Comfy / styleRegularLunar from ImThemes.
// The Studio shell is a custom immediate-mode Win32 canvas rather than Dear ImGui.
// ImGui's 0.549 purple alpha is pre-composited here because GDI COLORREF has no alpha.
static const COLORREF C_BG=0x00191919;       // WindowBg       RGB 25,25,25
static const COLORREF C_PANEL=0x00191919;    // Title/Menu     RGB 25,25,25
static const COLORREF C_PANEL2=0x00282828;   // FrameBg        RGB 40,40,40
static const COLORREF C_CARD=0x00191919;     // ChildBg transparent over WindowBg
static const COLORREF C_TEXT=0x00FFFFFF;     // Text           RGB 255,255,255
static const COLORREF C_MUTED=0x006C6C6C;    // TextDisabled composited over WindowBg
static const COLORREF C_ACCENT=0x00973652;   // RGB 82,54,151 = purple @ .549 over bg
static const COLORREF C_ACCENT2=0x00FF4D80;  // Full purple RGB 128,77,255 for accent text
static const COLORREF C_BORDER=0x00973652;   // Border purple @ .549
static const COLORREF C_SUCCESS=0x00973652;  // CheckMark purple @ .549
static const COLORREF C_HOVER=0x00973652;    // Button/Header hovered
static const COLORREF C_ACTIVE=0x00973652;   // Button/Header active
static const COLORREF C_SELECTED=0x00973652; // Tabs/selection

static LRESULT __stdcall MainProc(HWND,UINT,WPARAM,LPARAM);
static LRESULT __stdcall PreviewProc(HWND,UINT,WPARAM,LPARAM);

// ---- Studio shell -----------------------------------------------------------
// The shell is a single custom immediate-mode canvas. No standard Common Controls
// or native form widgets are created; only REX_PREVIEW remains a child
// window because it owns the OpenGL context for the 3D room viewport.

static void writeStartup(const char* text);

// ---- integrated updater helpers -------------------------------------------
// 0.3.687: Release-only updater; Release payload sanitization belongs to the build/staging pipeline. Source commits are never considered updates.
// The Studio queries GitHub's latest published Release, downloads exactly one
// binary/runtime ZIP asset, overlays it, and never compiles the editor on an end-user machine.
static void trimW(WCHAR* s){
    if(!s)return;int n=wlen(s);while(n>0&&(s[n-1]==' '||s[n-1]=='\r'||s[n-1]=='\n'||s[n-1]=='\t'))s[--n]=0;
    int b=0;while(s[b]==' '||s[b]=='\r'||s[b]=='\n'||s[b]=='\t')b++;if(b){int i=0;while(s[b+i]){s[i]=s[b+i];i++;}s[i]=0;}
}
static BOOL readSmallTextFile(const WCHAR* path,WCHAR* out,int cap){
    out[0]=0;HANDLE f=CreateFileW(path,GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE,0,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,0);if(f==INVALID_HANDLE_VALUE)return FALSE;
    char buf[4096];DWORD got=0;BOOL ok=ReadFile(f,buf,sizeof(buf)-1,&got,0);CloseHandle(f);if(!ok)return FALSE;buf[got]=0;const char* src=buf;if(got>=3&&(BYTE)buf[0]==0xEF&&(BYTE)buf[1]==0xBB&&(BYTE)buf[2]==0xBF)src=buf+3;utf8ToW(src,out,cap);trimW(out);return TRUE;
}
static BOOL readAnsiFile(const WCHAR* path,char* out,int cap){
    if(!out||cap<2)return FALSE;out[0]=0;HANDLE f=CreateFileW(path,GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE,0,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,0);if(f==INVALID_HANDLE_VALUE)return FALSE;
    int pos=0;for(;;){DWORD got=0;int room=cap-1-pos;if(room<=0)break;DWORD want=(DWORD)mini(room,2048);if(!ReadFile(f,out+pos,want,&got,0)||!got)break;pos+=(int)got;}CloseHandle(f);out[pos]=0;return pos>0;
}
static BOOL writeSmallTextFile(const WCHAR* path,const WCHAR* text){
    HANDLE f=CreateFileW(path,GENERIC_WRITE,FILE_SHARE_READ,0,CREATE_ALWAYS,FILE_ATTRIBUTE_NORMAL,0);if(f==INVALID_HANDLE_VALUE)return FALSE;
    char buf[4096];int n=WideCharToMultiByte(CP_UTF8,0,text,-1,buf,sizeof(buf),0,0);if(n<=0){CloseHandle(f);return FALSE;}DWORD wrote=0;BOOL ok=WriteFile(f,buf,(DWORD)(n-1),&wrote,0);CloseHandle(f);return ok;
}
static BOOL writeUtf8TextFileLarge(const WCHAR* path,const WCHAR* text){
    HANDLE f=CreateFileW(path,GENERIC_WRITE,FILE_SHARE_READ,0,CREATE_ALWAYS,FILE_ATTRIBUTE_NORMAL,0);if(f==INVALID_HANDLE_VALUE)return FALSE;
    BOOL ok=TRUE;int pos=0,total=wlen(text);char buf[4096];
    while(pos<total){int take=mini(1024,total-pos);int n=WideCharToMultiByte(CP_UTF8,0,text+pos,take,buf,sizeof(buf),0,0);if(n<=0){ok=FALSE;break;}DWORD wrote=0;if(!WriteFile(f,buf,(DWORD)n,&wrote,0)||wrote!=(DWORD)n){ok=FALSE;break;}pos+=take;}
    CloseHandle(f);return ok;
}
static void buildQuoted(WCHAR* out,int cap,const WCHAR* value){wcat(out,L"\"",cap);wcat(out,value,cap);wcat(out,L"\"",cap);}
static HANDLE spawnProcessRedirected(const WCHAR* exe,WCHAR* command,const WCHAR* cwd,const WCHAR* logPath){
    SECURITY_ATTRIBUTES sa;memset(&sa,0,sizeof(sa));sa.nLength=sizeof(sa);sa.bInheritHandle=TRUE;
    HANDLE log=CreateFileW(logPath,GENERIC_WRITE,FILE_SHARE_READ|FILE_SHARE_WRITE,&sa,CREATE_ALWAYS,FILE_ATTRIBUTE_NORMAL,0);if(log==INVALID_HANDLE_VALUE)return 0;
    STARTUPINFOW si;memset(&si,0,sizeof(si));si.cb=sizeof(si);si.dwFlags=STARTF_USESTDHANDLES;si.hStdOutput=log;si.hStdError=log;si.hStdInput=0;PROCESS_INFORMATION pi;memset(&pi,0,sizeof(pi));
    BOOL ok=CreateProcessW(exe,command,0,0,TRUE,CREATE_NO_WINDOW,0,cwd,&si,&pi);CloseHandle(log);if(!ok)return 0;if(pi.hThread)CloseHandle(pi.hThread);return pi.hProcess;
}
static void updaterSetError(const WCHAR* msg){
    if(g_updaterCheckProcess){CloseHandle(g_updaterCheckProcess);g_updaterCheckProcess=0;}if(g_updaterDownloadProcess){CloseHandle(g_updaterDownloadProcess);g_updaterDownloadProcess=0;}
    if(g_main){KillTimer(g_main,88);KillTimer(g_main,89);KillTimer(g_main,90);}wcpy(g_updaterError,msg,512);g_updaterState=UPDATER_ERROR;g_updaterProgress=0;if(g_main)InvalidateRect(g_main,0,FALSE);
}
static BOOL locateGit(WCHAR* out,int cap){
    const WCHAR* fixed1=L"C:\\Program Files\\Git\\cmd\\git.exe";const WCHAR* fixed2=L"C:\\Program Files\\Git\\bin\\git.exe";
    if(pathExists(fixed1)){wcpy(out,fixed1,cap);return TRUE;}if(pathExists(fixed2)){wcpy(out,fixed2,cap);return TRUE;}
    WCHAR local[MAX_PATHX];local[0]=0;if(GetEnvironmentVariableW(L"LOCALAPPDATA",local,MAX_PATHX)){WCHAR p[MAX_PATHX];joinPath(p,MAX_PATHX,local,L"Programs\\Git\\cmd\\git.exe");if(pathExists(p)){wcpy(out,p,cap);return TRUE;}}
    out[0]=0;return FALSE;
}
static BOOL locatePowerShell(WCHAR* out,int cap){
    WCHAR root[MAX_PATHX];root[0]=0;if(GetEnvironmentVariableW(L"SystemRoot",root,MAX_PATHX)){WCHAR p[MAX_PATHX];joinPath(p,MAX_PATHX,root,L"System32\\WindowsPowerShell\\v1.0\\powershell.exe");if(pathExists(p)){wcpy(out,p,cap);return TRUE;}}
    wcpy(out,L"powershell.exe",cap);return TRUE;
}
static BOOL extractTaggedValue(const char* text,const char* key,WCHAR* out,int cap){
    out[0]=0;if(!text||!key)return FALSE;int kl=0;while(key[kl])kl++;
    for(int i=0;text[i];){int start=i;while(text[i]&&text[i]!='\r'&&text[i]!='\n')i++;int end=i;while(text[i]=='\r'||text[i]=='\n')i++;if(end-start>kl+1){BOOL match=TRUE;for(int k=0;k<kl;k++)if(text[start+k]!=key[k]){match=FALSE;break;}if(match&&text[start+kl]=='='){char tmp[2048];int n=mini((int)sizeof(tmp)-1,end-(start+kl+1));for(int k=0;k<n;k++)tmp[k]=text[start+kl+1+k];tmp[n]=0;utf8ToW(tmp,out,cap);trimW(out);return out[0]!=0;}}}
    return FALSE;
}
static BOOL releaseIdsEqual(const WCHAR* a,const WCHAR* b){
    if(!a||!b)return FALSE;while(*a==' '||*a=='\t')a++;while(*b==' '||*b=='\t')b++;if((*a=='v'||*a=='V')&&a[1]>='0'&&a[1]<='9')a++;if((*b=='v'||*b=='V')&&b[1]>='0'&&b[1]<='9')b++;
    while(*a&&*b){
        if(*a>='0'&&*a<='9'&&*b>='0'&&*b<='9'){
            while(*a=='0'&&a[1]>='0'&&a[1]<='9')a++;
            while(*b=='0'&&b[1]>='0'&&b[1]<='9')b++;
            const WCHAR* ea=a;while(*ea>='0'&&*ea<='9')ea++;
            const WCHAR* eb=b;while(*eb>='0'&&*eb<='9')eb++;
            if((ea-a)!=(eb-b))return FALSE;
            while(a<ea){if(*a!=*b)return FALSE;a++;b++;}
            continue;
        }
        WCHAR ca=*a,cb=*b;if(ca>='a'&&ca<='z')ca-=32;if(cb>='a'&&cb<='z')cb-=32;
        if(ca!=cb)return FALSE;
        a++;b++;
    }
    return *a==0&&*b==0;
}
static BOOL writeReleaseUpdaterScript(WCHAR* outPath,int cap){
    joinPath(outPath,cap,g_updaterRoot,L"REX_release_updater.ps1");
    static const WCHAR* body=
        L"param(\r\n"
        L"    [Parameter(Mandatory=$true)][ValidateSet('Check','Download','Apply')][string]$Mode,\r\n"
        L"    [string]$RepoUrl = '',\r\n"
        L"    [string]$GitPath = '',\r\n"
        L"    [string]$ExpectedTag = '',\r\n"
        L"    [string]$ExpectedAsset = '',\r\n"
        L"    [string]$StagePath = '',\r\n"
        L"    [int]$ParentPid = 0,\r\n"
        L"    [string]$Payload = '',\r\n"
        L"    [string]$Install = '',\r\n"
        L"    [string]$Stage = '',\r\n"
        L"    [string]$ReleaseTag = '',\r\n"
        L"    [string]$ReleaseFile = '',\r\n"
        L"    [string]$ErrorFile = '',\r\n"
        L"    [string]$SelfExe = ''\r\n"
        L")\r\n"
        L"$ErrorActionPreference = 'Stop'\r\n"
        L"[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12\r\n"
        L"\r\n"
        L"function Parse-Repo([string]$Url) {\r\n"
        L"    $u = $Url.Trim().TrimEnd('/')\r\n"
        L"    if ($u.EndsWith('.git', [System.StringComparison]::OrdinalIgnoreCase)) { $u = $u.Substring(0, $u.Length - 4) }\r\n"
        L"    if ($u -match 'github\\.com[/:]([^/]+)/([^/]+)$') {\r\n"
        L"        return [pscustomobject]@{ Owner = $matches[1]; Repo = $matches[2] }\r\n"
        L"    }\r\n"
        L"    throw \"Repository must be a GitHub URL such as https://github.com/OWNER/REPO\"\r\n"
        L"}\r\n"
        L"\r\n"
        L"function Get-GitCredentialToken([string]$Git, [string]$Owner, [string]$Repo) {\r\n"
        L"    if ($env:GH_TOKEN) { return $env:GH_TOKEN }\r\n"
        L"    if ($env:GITHUB_TOKEN) { return $env:GITHUB_TOKEN }\r\n"
        L"    if ([string]::IsNullOrWhiteSpace($Git) -or !(Test-Path -LiteralPath $Git)) { return $null }\r\n"
        L"    try {\r\n"
        L"        $psi = New-Object System.Diagnostics.ProcessStartInfo\r\n"
        L"        $psi.FileName = $Git\r\n"
        L"        $psi.Arguments = 'credential fill'\r\n"
        L"        $psi.UseShellExecute = $false\r\n"
        L"        $psi.CreateNoWindow = $true\r\n"
        L"        $psi.RedirectStandardInput = $true\r\n"
        L"        $psi.RedirectStandardOutput = $true\r\n"
        L"        $psi.RedirectStandardError = $true\r\n"
        L"        $p = [System.Diagnostics.Process]::Start($psi)\r\n"
        L"        $p.StandardInput.Write(\"protocol=https`nhost=github.com`npath=$Owner/$Repo.git`n`n\")\r\n"
        L"        $p.StandardInput.Close()\r\n"
        L"        $stdout = $p.StandardOutput.ReadToEnd()\r\n"
        L"        $null = $p.StandardError.ReadToEnd()\r\n"
        L"        $p.WaitForExit()\r\n"
        L"        if ($p.ExitCode -ne 0) { return $null }\r\n"
        L"        foreach ($line in ($stdout -split \"`r?`n\")) {\r\n"
        L"            if ($line.StartsWith('password=', [System.StringComparison]::OrdinalIgnoreCase)) {\r\n"
        L"                return $line.Substring(9)\r\n"
        L"            }\r\n"
        L"        }\r\n"
        L"    } catch {}\r\n"
        L"    return $null\r\n"
        L"}\r\n"
        L"\r\n"
        L"function New-Headers([string]$Token, [bool]$Binary) {\r\n"
        L"    $accept = if ($Binary) { 'application/octet-stream' } else { 'application/vnd.github+json' }\r\n"
        L"    $h = @{\r\n"
        L"        'Accept' = $accept\r\n"
        L"        'X-GitHub-Api-Version' = '2026-03-10'\r\n"
        L"        'User-Agent' = 'Rain-Editor-Xtreme-Updater'\r\n"
        L"    }\r\n"
        L"    if (![string]::IsNullOrWhiteSpace($Token)) { $h['Authorization'] = \"Bearer $Token\" }\r\n"
        L"    return $h\r\n"
        L"}\r\n"
        L"\r\n"
        L"function Invoke-GitHubJson([string]$Uri, [string]$Token) {\r\n"
        L"    return Invoke-RestMethod -UseBasicParsing -Method Get -Uri $Uri -Headers (New-Headers $Token $false)\r\n"
        L"}\r\n"
        L"\r\n"
        L"function Resolve-Release([string]$Owner, [string]$Repo, [string]$Tag, [string]$Git) {\r\n"
        L"    $uri = if ([string]::IsNullOrWhiteSpace($Tag)) {\r\n"
        L"        \"https://api.github.com/repos/$Owner/$Repo/releases/latest\"\r\n"
        L"    } else {\r\n"
        L"        \"https://api.github.com/repos/$Owner/$Repo/releases/tags/$([Uri]::EscapeDataString($Tag))\"\r\n"
        L"    }\r\n"
        L"    try {\r\n"
        L"        return [pscustomobject]@{ Release = (Invoke-GitHubJson $uri ''); Token = '' }\r\n"
        L"    } catch {\r\n"
        L"        $token = Get-GitCredentialToken $Git $Owner $Repo\r\n"
        L"        if (![string]::IsNullOrWhiteSpace($token)) {\r\n"
        L"            try { return [pscustomobject]@{ Release = (Invoke-GitHubJson $uri $token); Token = $token } } catch {\r\n"
        L"                if ([string]::IsNullOrWhiteSpace($Tag)) {\r\n"
        L"                    try {\r\n"
        L"                        $null = Invoke-GitHubJson \"https://api.github.com/repos/$Owner/$Repo\" $token\r\n"
        L"                        return [pscustomobject]@{ Release = $null; Token = $token }\r\n"
        L"                    } catch {}\r\n"
        L"                }\r\n"
        L"                throw\r\n"
        L"            }\r\n"
        L"        }\r\n"
        L"        if ([string]::IsNullOrWhiteSpace($Tag)) {\r\n"
        L"            try {\r\n"
        L"                $null = Invoke-GitHubJson \"https://api.github.com/repos/$Owner/$Repo\" ''\r\n"
        L"                return [pscustomobject]@{ Release = $null; Token = '' }\r\n"
        L"            } catch {}\r\n"
        L"        }\r\n"
        L"        throw \"GitHub Release access failed. For a private repository, sign into GitHub through Git for Windows / Git Credential Manager first.\"\r\n"
        L"    }\r\n"
        L"}\r\n"
        L"\r\n"
        L"function Select-UpdateAsset($Release, [string]$ExpectedName) {\r\n"
        L"    if ($null -eq $Release) { return $null }\r\n"
        L"    $assets = @($Release.assets | Where-Object { $_.state -eq 'uploaded' -and $_.name -match '(?i)\\.zip$' })\r\n"
        L"    if (![string]::IsNullOrWhiteSpace($ExpectedName)) {\r\n"
        L"        $exact = @($assets | Where-Object { $_.name -eq $ExpectedName })\r\n"
        L"        if ($exact.Count -eq 1) { return $exact[0] }\r\n"
        L"        throw \"Release '$($Release.tag_name)' no longer contains expected updater asset '$ExpectedName'.\"\r\n"
        L"    }\r\n"
        L"    $preferred = @($assets | Where-Object { $_.name -match '(?i)^(rain[ _.-]*editor[ _.-]*xtreme|rex).*(windows|win|update|release)?.*\\.zip$' })\r\n"
        L"    if ($preferred.Count -eq 1) { return $preferred[0] }\r\n"
        L"    if ($assets.Count -eq 1) { return $assets[0] }\r\n"
        L"    if ($assets.Count -eq 0) { throw \"Release '$($Release.tag_name)' has no ZIP asset. Attach one binary/runtime ZIP to the GitHub Release.\" }\r\n"
        L"    throw \"Release '$($Release.tag_name)' has multiple ZIP assets. Name the updater ZIP with a REX/Rain_Editor_Xtreme prefix.\"\r\n"
        L"}\r\n"
        L"\r\n"
        L"if ($Mode -eq 'Apply') {\r\n"
        L"    Write-Host 'Applying REX update, please wait...'\r\n"
        L"    if ($ParentPid -gt 0) {\r\n"
        L"        $deadline = (Get-Date).AddSeconds(60)\r\n"
        L"        while ((Get-Process -Id $ParentPid -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) { Start-Sleep -Milliseconds 250 }\r\n"
        L"    }\r\n"
        L"    $coreOk = Test-Path (Join-Path $Payload 'REXStudioCore.exe')\r\n"
        L"    $editorOk = Test-Path (Join-Path $Payload 'Editor\\bin-imgui\\Rain_Editor_Xtreme.exe')\r\n"
        L"    if (-not $coreOk -or -not $editorOk) {\r\n"
        L"        'Release payload is invalid: prebuilt StudioCore or Editor binary is missing.' | Out-File -LiteralPath $ErrorFile -Encoding ascii\r\n"
        L"        if (Test-Path $SelfExe) { Start-Process $SelfExe }\r\n"
        L"        exit 2\r\n"
        L"    }\r\n"
        L"    Stop-Process -Name Rain_Editor_Xtreme -Force -ErrorAction SilentlyContinue\r\n"
        L"    Stop-Process -Name REXStudioCore -Force -ErrorAction SilentlyContinue\r\n"
        L"    Write-Host 'Copying new files...'\r\n"
        L"    & robocopy $Payload $Install /E /IS /IT /R:3 /W:1 /COPY:DAT /DCOPY:DAT /NFL /NDL /NJH /NJS /NP /XF settings.ini .gitignore .gitattributes /XD .git | Out-Null\r\n"
        L"    $rc = $LASTEXITCODE\r\n"
        L"    if ($rc -ge 8) {\r\n"
        L"        \"Release apply failed while replacing files. Robocopy exit code: $rc\" | Out-File -LiteralPath $ErrorFile -Encoding ascii\r\n"
        L"        if (Test-Path $SelfExe) { Start-Process $SelfExe }\r\n"
        L"        exit $rc\r\n"
        L"    }\r\n"
        L"    $installCore = Join-Path $Install 'REXStudioCore.exe'\r\n"
        L"    if (-not (Test-Path $installCore)) {\r\n"
        L"        'Release files were copied, but installed REXStudioCore.exe is missing.' | Out-File -LiteralPath $ErrorFile -Encoding ascii\r\n"
        L"        if (Test-Path $SelfExe) { Start-Process $SelfExe }\r\n"
        L"        exit 3\r\n"
        L"    }\r\n"
        L"    if ($SelfExe -ne $installCore) {\r\n"
        L"        try { Copy-Item -LiteralPath $installCore -Destination $SelfExe -Force -ErrorAction Stop } catch {\r\n"
        L"            'Release files were copied, but Windows could not replace the current Studio executable.' | Out-File -LiteralPath $ErrorFile -Encoding ascii\r\n"
        L"            if (Test-Path $SelfExe) { Start-Process $SelfExe }\r\n"
        L"            exit 3\r\n"
        L"        }\r\n"
        L"    }\r\n"
        L"    $ReleaseTag | Out-File -LiteralPath $ReleaseFile -Encoding ascii\r\n"
        L"    Remove-Item -LiteralPath $ErrorFile -ErrorAction SilentlyContinue\r\n"
        L"    if (Test-Path $SelfExe) { Start-Process $SelfExe; Start-Sleep -Milliseconds 500; Remove-Item -LiteralPath $Stage -Recurse -Force -ErrorAction SilentlyContinue; exit 0 }\r\n"
        L"    ('Release was applied, but the Studio executable path no longer exists: ' + $SelfExe) | Out-File -LiteralPath $ErrorFile -Encoding ascii\r\n"
        L"    exit 4\r\n"
        L"}\r\n"
        L"$repoInfo = Parse-Repo $RepoUrl\r\n"
        L"$resolved = Resolve-Release $repoInfo.Owner $repoInfo.Repo $ExpectedTag $GitPath\r\n"
        L"$release = $resolved.Release\r\n"
        L"$token = $resolved.Token\r\n"
        L"\r\n"
        L"if ($Mode -eq 'Check') {\r\n"
        L"    if ($null -eq $release) {\r\n"
        L"        Write-Output 'none=1'\r\n"
        L"        exit 0\r\n"
        L"    }\r\n"
        L"    $asset = Select-UpdateAsset $release ''\r\n"
        L"    Write-Output (\"tag=\" + [string]$release.tag_name)\r\n"
        L"    Write-Output (\"asset=\" + [string]$asset.name)\r\n"
        L"    Write-Output (\"asset_id=\" + [string]$asset.id)\r\n"
        L"    Write-Output (\"size=\" + [string]$asset.size)\r\n"
        L"    exit 0\r\n"
        L"}\r\n"
        L"\r\n"
        L"if ([string]::IsNullOrWhiteSpace($ExpectedTag) -or [string]::IsNullOrWhiteSpace($ExpectedAsset) -or [string]::IsNullOrWhiteSpace($StagePath)) {\r\n"
        L"    throw 'Download mode requires ExpectedTag, ExpectedAsset and StagePath.'\r\n"
        L"}\r\n"
        L"$asset = Select-UpdateAsset $release $ExpectedAsset\r\n"
        L"if (Test-Path -LiteralPath $StagePath) { Remove-Item -LiteralPath $StagePath -Recurse -Force }\r\n"
        L"New-Item -ItemType Directory -Path $StagePath -Force | Out-Null\r\n"
        L"$zipPath = Join-Path $StagePath 'release.zip'\r\n"
        L"$payloadPath = Join-Path $StagePath 'payload'\r\n"
        L"New-Item -ItemType Directory -Path $payloadPath -Force | Out-Null\r\n"
        L"Invoke-WebRequest -UseBasicParsing -Uri ([string]$asset.url) -Headers (New-Headers $token $true) -OutFile $zipPath\r\n"
        L"if ($asset.digest -and ([string]$asset.digest) -match '^sha256:([0-9a-fA-F]{64})$') {\r\n"
        L"    $actual = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash\r\n"
        L"    if ($actual -ne $matches[1]) { throw 'Downloaded release asset SHA-256 digest does not match GitHub metadata.' }\r\n"
        L"}\r\n"
        L"Expand-Archive -LiteralPath $zipPath -DestinationPath $payloadPath -Force\r\n"
        L"Remove-Item -LiteralPath $zipPath -Force\r\n"
        L"Write-Output 'ok=1'\r\n"
        L"exit 0\r\n";
    DeleteFileW(outPath);return writeUtf8TextFileLarge(outPath,body);
}
static void appendPsArg(WCHAR* cmd,int cap,const WCHAR* name,const WCHAR* value){wcat(cmd,L" ",cap);wcat(cmd,name,cap);wcat(cmd,L" ",cap);quoteArg(cmd,cap,value?value:L"");}
static BOOL spawnReleaseScript(BOOL download,HANDLE* outProcess,const WCHAR* logPath){
    WCHAR ps[MAX_PATHX],script[MAX_PATHX],git[MAX_PATHX];if(!locatePowerShell(ps,MAX_PATHX))return FALSE;if(!writeReleaseUpdaterScript(script,MAX_PATHX))return FALSE;git[0]=0;locateGit(git,MAX_PATHX);
    WCHAR cmd[16384];cmd[0]=0;quoteArg(cmd,16384,ps);wcat(cmd,L" -NoLogo -NoProfile -ExecutionPolicy Bypass -File ",16384);quoteArg(cmd,16384,script);appendPsArg(cmd,16384,L"-Mode",download?L"Download":L"Check");appendPsArg(cmd,16384,L"-RepoUrl",g_updaterRepo);appendPsArg(cmd,16384,L"-GitPath",git);
    if(download){appendPsArg(cmd,16384,L"-ExpectedTag",g_updaterRemoteCommit);appendPsArg(cmd,16384,L"-ExpectedAsset",g_updaterRemoteAsset);appendPsArg(cmd,16384,L"-StagePath",g_updaterStage);}
    *outProcess=spawnProcessRedirected(ps,cmd,g_appDir,logPath);return *outProcess!=0;
}
static void finishUpdaterCheck(DWORD ec){
    if(g_updaterCheckProcess){CloseHandle(g_updaterCheckProcess);g_updaterCheckProcess=0;}if(g_main)KillTimer(g_main,88);
    if(ec!=0){g_updaterState=UPDATER_IDLE;writeStartup("updater_release_check_failed_silent");if(g_main)InvalidateRect(g_main,0,FALSE);return;}
    char text[16384];if(!readAnsiFile(g_updaterCheckLog,text,sizeof(text))){g_updaterState=UPDATER_IDLE;writeStartup("updater_release_check_nodata_silent");if(g_main)InvalidateRect(g_main,0,FALSE);return;}
    WCHAR none[16];if(extractTaggedValue(text,"none",none,16)){g_updaterState=UPDATER_IDLE;g_updaterRemoteCommit[0]=0;g_updaterRemoteAsset[0]=0;wcpy(g_updaterStatus,L"No published release",256);if(g_main)InvalidateRect(g_main,0,FALSE);return;}
    WCHAR tag[96],asset[260];if(!extractTaggedValue(text,"tag",tag,96)||!extractTaggedValue(text,"asset",asset,260)){g_updaterState=UPDATER_IDLE;writeStartup("updater_release_parse_failed_silent");if(g_main)InvalidateRect(g_main,0,FALSE);return;}
    wcpy(g_updaterRemoteCommit,tag,96);wcpy(g_updaterRemoteAsset,asset,260);
    if(!g_updaterInstalledCommit[0]||!releaseIdsEqual(g_updaterInstalledCommit,g_updaterRemoteCommit)){g_updaterState=UPDATER_AVAILABLE;wcpy(g_updaterStatus,L"New GitHub Release available",256);}else{g_updaterState=UPDATER_IDLE;wcpy(g_updaterStatus,L"Latest Release already installed",256);}
    writeStartup("updater_release_check_done");if(g_main)InvalidateRect(g_main,0,FALSE);
}
static void pollUpdaterCheck(){
    if(!g_updaterCheckProcess)return;DWORD ec=STILL_ACTIVE;if(!GetExitCodeProcess(g_updaterCheckProcess,&ec)){finishUpdaterCheck(1);return;}if(ec==STILL_ACTIVE)return;finishUpdaterCheck(ec);
}
static BOOL startUpdaterCheck(){
    // No configured endpoint in beta builds means updater disabled, never "ask for URL".
    if(!g_updaterRepo[0]){g_updaterState=UPDATER_IDLE;g_updaterRepoEditing=FALSE;if(g_main)InvalidateRect(g_main,0,FALSE);return FALSE;}
    if(g_updaterCheckProcess){CloseHandle(g_updaterCheckProcess);g_updaterCheckProcess=0;}joinPath(g_updaterCheckLog,MAX_PATHX,g_updaterRoot,L"github_release_check.log");DeleteFileW(g_updaterCheckLog);
    g_updaterState=UPDATER_CHECKING;g_updaterProgress=0;wcpy(g_updaterStatus,L"Checking latest GitHub Release...",256);writeStartup("updater_release_check_spawn");if(!spawnReleaseScript(FALSE,&g_updaterCheckProcess,g_updaterCheckLog)){g_updaterState=UPDATER_IDLE;writeStartup("updater_release_spawn_failed_silent");if(g_main)InvalidateRect(g_main,0,FALSE);return FALSE;}if(g_main)SetTimer(g_main,88,150,0);return TRUE;
}
static BOOL updaterPayloadRootValid(const WCHAR* root){
    WCHAR core[MAX_PATHX],editor[MAX_PATHX];joinPath(core,MAX_PATHX,root,L"REXStudioCore.exe");joinPath(editor,MAX_PATHX,root,L"Editor\\bin-imgui\\Rain_Editor_Xtreme.exe");return pathExists(core)&&pathExists(editor);
}
static BOOL resolveUpdaterPayload(){
    WCHAR payload[MAX_PATHX];joinPath(payload,MAX_PATHX,g_updaterStage,L"payload");if(updaterPayloadRootValid(payload)){wcpy(g_updaterPayload,payload,MAX_PATHX);return TRUE;}
    WCHAR pattern[MAX_PATHX];joinPath(pattern,MAX_PATHX,payload,L"*");WIN32_FIND_DATAW fd;HANDLE h=FindFirstFileW(pattern,&fd);if(h==INVALID_HANDLE_VALUE)return FALSE;BOOL ok=FALSE;do{if((fd.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY)&&fd.cFileName[0]!='.'){WCHAR child[MAX_PATHX];joinPath(child,MAX_PATHX,payload,fd.cFileName);if(updaterPayloadRootValid(child)){wcpy(g_updaterPayload,child,MAX_PATHX);ok=TRUE;break;}}}while(FindNextFileW(h,&fd));FindClose(h);return ok;
}
static void makeUniqueUpdaterStage(){
    WCHAR pid[32],attempt[32],name[160];intToW((int)GetCurrentProcessId(),pid,32);intToW(++g_updaterStageAttempt,attempt,32);wcpy(name,L"release-stage-",160);for(int i=0;g_updaterRemoteCommit[i]&&i<24;i++){WCHAR c=g_updaterRemoteCommit[i];if((c>='0'&&c<='9')||(c>='A'&&c<='Z')||(c>='a'&&c<='z')||c=='-'||c=='_'||c=='.'){WCHAR one[2]={c,0};wcat(name,one,160);}}wcat(name,L"-",160);wcat(name,pid,160);wcat(name,L"-",160);wcat(name,attempt,160);joinPath(g_updaterStage,MAX_PATHX,g_updaterRoot,name);
}
static BOOL writeUpdaterApplyBatch(WCHAR* outBatch,int cap){
    joinPath(outBatch,cap,g_updaterRoot,L"REX_apply_update.bat");
    static const WCHAR* body=
        L"@echo off\r\n"
        L"title REX Update - applying, please wait\r\n"
        L"setlocal EnableExtensions DisableDelayedExpansion\r\n"
        L"echo Applying REX update, please wait...\r\n"
        L"set \"PARENT_PID=%~1\"\r\n"
        L"set \"PAYLOAD=%~2\"\r\n"
        L"set \"INSTALL=%~3\"\r\n"
        L"set \"STAGE=%~4\"\r\n"
        L"set \"RELEASE=%~5\"\r\n"
        L"set \"RELEASE_FILE=%~6\"\r\n"
        L"set \"ERROR_FILE=%~7\"\r\n"
        L"set \"SELF_EXE=%~8\"\r\n"
        L"ping -n 4 127.0.0.1 >nul 2>&1\r\n"
        L"if not exist \"%PAYLOAD%\\REXStudioCore.exe\" goto invalid_stage\r\n"
        L"if not exist \"%PAYLOAD%\\Editor\\bin-imgui\\Rain_Editor_Xtreme.exe\" goto invalid_stage\r\n"
        L"taskkill /F /IM Rain_Editor_Xtreme.exe >nul 2>&1\r\n"
        L"taskkill /F /IM REXStudioCore.exe >nul 2>&1\r\n"
        L"attrib -R \"%INSTALL%\\*\" /S /D >nul 2>&1\r\n"
        L"echo Copying new files...\r\n"
        L"robocopy \"%PAYLOAD%\" \"%INSTALL%\" /E /IS /IT /R:3 /W:1 /COPY:DAT /DCOPY:DAT /NFL /NDL /NJH /NJS /NP /XF settings.ini .gitignore .gitattributes /XD .git\r\n"
        L"set \"RC=%ERRORLEVEL%\"\r\n"
        L"if %RC% GEQ 8 goto copy_failed\r\n"
        L"rem GitHub Release contains prebuilt runtime binaries. Never compile on the user machine.\r\n"
        L"set \"INSTALL_CORE=%INSTALL%\\REXStudioCore.exe\"\r\n"
        L"if not exist \"%INSTALL_CORE%\" goto core_install_missing\r\n"
        L"if /I \"%SELF_EXE%\"==\"%INSTALL_CORE%\" goto core_ready\r\n"
        L"copy /Y \"%INSTALL_CORE%\" \"%SELF_EXE%\" >nul 2>&1\r\n"
        L"if errorlevel 1 goto core_alias_copy_failed\r\n"
        L":core_ready\r\n"
        L"> \"%RELEASE_FILE%\" echo %RELEASE%\r\n"
        L"del /q \"%ERROR_FILE%\" >nul 2>&1\r\n"
        L"if not exist \"%SELF_EXE%\" goto restart_missing\r\n"
        L"start \"\" \"%SELF_EXE%\"\r\n"
        L"if errorlevel 1 goto restart_failed\r\n"
        L"rd /s /q \"%STAGE%\" >nul 2>&1\r\n"
        L"del /q \"%~f0\" >nul 2>&1\r\n"
        L"exit /b 0\r\n"
        L":invalid_stage\r\n"
        L"> \"%ERROR_FILE%\" echo Release payload is invalid: prebuilt StudioCore or Editor binary is missing.\r\n"
        L"goto restart_after_error\r\n"
        L":copy_failed\r\n"
        L"> \"%ERROR_FILE%\" echo Release apply failed while replacing files. Robocopy exit code: %RC%\r\n"
        L"goto restart_after_error\r\n"
        L":core_install_missing\r\n"
        L"> \"%ERROR_FILE%\" echo Release files were copied, but installed REXStudioCore.exe is missing.\r\n"
        L"goto restart_after_error\r\n"
        L":core_alias_copy_failed\r\n"
        L"> \"%ERROR_FILE%\" echo Release files were copied, but Windows could not replace the current Studio executable.\r\n"
        L"goto restart_after_error\r\n"
        L":restart_missing\r\n"
        L"> \"%ERROR_FILE%\" echo Release was applied, but the Studio executable path no longer exists: %SELF_EXE%\r\n"
        L"exit /b 4\r\n"
        L":restart_failed\r\n"
        L"> \"%ERROR_FILE%\" echo Release was applied, but Windows could not restart Studio: %SELF_EXE%\r\n"
        L"exit /b 5\r\n"
        L":restart_after_error\r\n"
        L"if exist \"%SELF_EXE%\" start \"\" \"%SELF_EXE%\"\r\n"
        L"exit /b %RC%\r\n";
    DeleteFileW(outBatch);return writeSmallTextFile(outBatch,body);
}
static BOOL launchUpdaterApplyBatch(WCHAR* outLaunchError,int cap){
    if(outLaunchError&&cap>0)outLaunchError[0]=0;g_updaterApplyWin32Error=0;WCHAR script[MAX_PATHX];if(!writeReleaseUpdaterScript(script,MAX_PATHX)){g_updaterApplyWin32Error=GetLastError();if(outLaunchError&&cap>0)wcpy(outLaunchError,L"Could not create the temporary Release apply script.",cap);return FALSE;}
    WCHAR ps[MAX_PATHX];if(!locatePowerShell(ps,MAX_PATHX)){if(outLaunchError&&cap>0)wcpy(outLaunchError,L"PowerShell was not found for the Release apply script.",cap);return FALSE;}
    WCHAR pid[32];intToW((int)GetCurrentProcessId(),pid,32);WCHAR cmd[16384];cmd[0]=0;wcpy(cmd,L"\"",16384);wcat(cmd,ps,16384);wcat(cmd,L"\" -NoLogo -NoProfile -ExecutionPolicy Bypass -File \"",16384);wcat(cmd,script,16384);wcat(cmd,L"\" -Mode Apply -ParentPid ",16384);wcat(cmd,pid,16384);wcat(cmd,L" -Payload \"",16384);wcat(cmd,g_updaterPayload,16384);wcat(cmd,L"\" -Install \"",16384);wcat(cmd,g_appDir,16384);wcat(cmd,L"\" -Stage \"",16384);wcat(cmd,g_updaterStage,16384);wcat(cmd,L"\" -ReleaseTag \"",16384);wcat(cmd,g_updaterRemoteCommit,16384);wcat(cmd,L"\" -ReleaseFile \"",16384);wcat(cmd,g_updaterCommitFile,16384);wcat(cmd,L"\" -ErrorFile \"",16384);wcat(cmd,g_updaterApplyErrorFile,16384);wcat(cmd,L"\" -SelfExe \"",16384);wcat(cmd,g_selfExe,16384);wcat(cmd,L"\"",16384);
    STARTUPINFOW si;memset(&si,0,sizeof(si));si.cb=sizeof(si);PROCESS_INFORMATION pi;memset(&pi,0,sizeof(pi));if(CreateProcessW(ps,cmd,0,0,FALSE,0,0,g_updaterRoot,&si,&pi)){if(pi.hThread)CloseHandle(pi.hThread);if(pi.hProcess)CloseHandle(pi.hProcess);return TRUE;}
    g_updaterApplyWin32Error=GetLastError();WCHAR code[32];intToW((int)g_updaterApplyWin32Error,code,32);if(outLaunchError&&cap>0){wcpy(outLaunchError,L"Windows could not launch the Release apply script. Win32 error ",cap);wcat(outLaunchError,code,cap);wcat(outLaunchError,L".",cap);}return FALSE;
}
static void finishUpdaterDownload(DWORD ec){
    if(g_updaterDownloadProcess){CloseHandle(g_updaterDownloadProcess);g_updaterDownloadProcess=0;}if(g_main)KillTimer(g_main,89);if(ec!=0){updaterSetError(L"The GitHub Release asset download failed. See github_release_download.log.");writeStartup("updater_release_download_failed");return;}
    g_updaterProgress=84;wcpy(g_updaterStatus,L"Validating Release runtime package...",256);if(g_main)InvalidateRect(g_main,0,FALSE);if(!resolveUpdaterPayload()){updaterSetError(L"The Release ZIP must contain prebuilt REXStudioCore.exe and Editor\\bin-imgui\\Rain_Editor_Xtreme.exe. Source/build files are not required.");writeStartup("updater_release_payload_invalid");return;}
    g_updaterProgress=94;wcpy(g_updaterStatus,L"Preparing binary update...",256);if(g_main)InvalidateRect(g_main,0,FALSE);WCHAR launchErr[512];BOOL applyLaunched=launchUpdaterApplyBatch(launchErr,512);if(!applyLaunched){if(!launchErr[0])wcpy(launchErr,L"Windows could not launch the Release apply script.",512);writeSmallTextFile(g_updaterApplyErrorFile,launchErr);writeStartup("updater_release_apply_deferred_error");}else writeStartup("updater_release_apply_started");g_updaterProgress=100;wcpy(g_updaterStatus,L"Release staged. Restarting Studio...",256);if(g_main){InvalidateRect(g_main,0,FALSE);SetTimer(g_main,90,350,0);}
}
static void pollUpdaterDownload(){
    if(!g_updaterDownloadProcess)return;DWORD ec=STILL_ACTIVE;if(!GetExitCodeProcess(g_updaterDownloadProcess,&ec)){finishUpdaterDownload(1);return;}if(ec==STILL_ACTIVE){if(g_updaterProgress<72)g_updaterProgress+=2;if(g_main)InvalidateRect(g_main,0,FALSE);return;}finishUpdaterDownload(ec);
}
static void startUpdaterInstall(){
    if(g_updaterState!=UPDATER_AVAILABLE)return;makeUniqueUpdaterStage();joinPath(g_updaterDownloadLog,MAX_PATHX,g_updaterRoot,L"github_release_download.log");DeleteFileW(g_updaterDownloadLog);DeleteFileW(g_updaterApplyErrorFile);g_updaterPayload[0]=0;g_updaterState=UPDATER_DOWNLOADING;g_updaterProgress=8;wcpy(g_updaterStatus,L"Downloading GitHub Release asset...",256);writeStartup("updater_release_download_spawn");if(!spawnReleaseScript(TRUE,&g_updaterDownloadProcess,g_updaterDownloadLog)){updaterSetError(L"Could not start the GitHub Release downloader.");return;}if(g_main){SetTimer(g_main,89,250,0);InvalidateRect(g_main,0,FALSE);}
}
static void initUpdater(){
    // Official publisher endpoint. The startup check stays silent unless a newer
    // published GitHub Release exists (MSG_UPDATER_INIT -> startUpdaterCheck).
    wcpy(g_updaterRepo,L"https://github.com/skretcher4/Rain-Editor-Extreme",1024);
    g_updaterRepoEdit[0]=0;
    g_updaterRepoEditing=FALSE;
    g_updaterState=UPDATER_IDLE;
    g_updaterStatus[0]=0;
    g_updaterError[0]=0;
    g_updaterRemoteCommit[0]=0;
    g_updaterRemoteAsset[0]=0;
    // Installed release tag written by the apply step wins; fall back to shipped STUDIO_VERSION.txt.
    {WCHAR v[MAX_PATHX];if(readSmallTextFile(g_updaterCommitFile,v,MAX_PATHX))wcpy(g_updaterInstalledCommit,v,96);}
    {WCHAR v[MAX_PATHX],vf[MAX_PATHX];joinPath(vf,MAX_PATHX,g_appDir,L"STUDIO_VERSION.txt");if(!g_updaterInstalledCommit[0]&&readSmallTextFile(vf,v,MAX_PATHX))wcpy(g_updaterInstalledCommit,v,96);}
    if(!g_updaterInstalledCommit[0])wcpy(g_updaterInstalledCommit,L"v1.0",96);
    writeStartup("updater_enabled_release_check");
}

// ---- settings / output -----------------------------------------------------
static int clampiEarly(int v,int lo,int hi){return v<lo?lo:(v>hi?hi:v);}
static void computeOutput(RoomJob* j){ WCHAR destRoot[MAX_PATHX],regionDir[MAX_PATHX],file[400]; if(g_voxelsFolder[0])wcpy(destRoot,g_voxelsFolder,MAX_PATHX); else joinPath(destRoot,MAX_PATHX,g_appDir,L"rendered"); joinPath(regionDir,MAX_PATHX,destRoot,j->region); wcpy(file,j->stem,400);wcat(file,L"_VoxelWorld.vwroom.gz",400);joinPath(j->output,MAX_PATHX,regionDir,file); }
static void ensureJobOutputDir(RoomJob* j){ WCHAR dir[MAX_PATHX];wcpy(dir,j->output,MAX_PATHX);WCHAR* slash=wlast(dir,'\\');if(slash){*slash=0;ensureDirRecursive(dir);} }
static int defaultRenderThreads(){
    DWORD logical=GetActiveProcessorCount((WORD)0xFFFF);
    if(logical<1)logical=1;
    g_maxRoomRenderThreads=(int)logical;
    // SMT2 machines: logical/2 == (physical cores + logical threads) / 3.
    // This matches REX's conservative default while still allowing the logical-thread maximum.
    int d=(int)logical/2;
    return maxi(1,d);
}
static void loadSettings(){
    GetPrivateProfileStringW(L"Preferences",L"RainWorldVoxelsFolder",L"",g_voxelsFolder,MAX_PATHX,g_settingsPath);
    if(!g_voxelsFolder[0]){
        WCHAR legacy[MAX_PATHX]; joinPath(legacy,MAX_PATHX,g_appDir,L"settings.ini");
        GetPrivateProfileStringW(L"Preferences",L"RainWorldVoxelsFolder",L"",g_voxelsFolder,MAX_PATHX,legacy);
        if(g_voxelsFolder[0]) WritePrivateProfileStringW(L"Preferences",L"RainWorldVoxelsFolder",g_voxelsFolder,g_settingsPath);
    }
    int def=defaultRenderThreads();
    WCHAR defW[24],value[24];intToW(def,defW,24);
    GetPrivateProfileStringW(L"Preferences",L"SimultaneousRoomRenderThreads",defW,value,24,g_settingsPath);
    int v=0;for(int i=0;value[i]>='0'&&value[i]<='9';i++)v=v*10+(value[i]-'0');
    g_simultaneousRoomRenderThreads=clampiEarly(v? v:def,1,g_maxRoomRenderThreads);
    WCHAR welcome[8];GetPrivateProfileStringW(L"Preferences",L"WelcomeShown",L"0",welcome,8,g_settingsPath);g_welcomeShown=(welcome[0]=='1');
}
static void saveSettings(){
    WritePrivateProfileStringW(L"Preferences",L"RainWorldVoxelsFolder",g_voxelsFolder,g_settingsPath);
    WCHAR v[24];intToW(g_simultaneousRoomRenderThreads,v,24);
    WritePrivateProfileStringW(L"Preferences",L"SimultaneousRoomRenderThreads",v,g_settingsPath);
    WritePrivateProfileStringW(L"Preferences",L"WelcomeShown",g_welcomeShown?L"1":L"0",g_settingsPath);
}

// ---- render queue ----------------------------------------------------------
static void refreshRenderList(){for(int i=0;i<g_jobCount;i++)computeOutput(&g_jobs[i]);if(g_selectedJob>=g_jobCount)g_selectedJob=g_jobCount-1;if(g_main)InvalidateRect(g_main,0,FALSE);}
static BOOL jobAlready(const WCHAR* p){ for(int i=0;i<g_jobCount;i++){ int a=wlen(g_jobs[i].path),b=wlen(p); if(a==b){BOOL eq=TRUE;for(int k=0;k<a;k++)if(!weqci(g_jobs[i].path[k],p[k])){eq=FALSE;break;}if(eq)return TRUE;}}return FALSE; }
static void addFile(const WCHAR* p){ if(g_rendering||g_jobCount>=511||!endsTxt(p)||jobAlready(p))return; RoomJob* j=&g_jobs[g_jobCount++];memset(j,0,sizeof(*j));wcpy(j->path,p,MAX_PATHX);getStemRegion(p,j->stem,260,j->region,32);wcpy(j->status,L"Queued",96);computeOutput(j);refreshRenderList();InvalidateRect(g_main,0,FALSE); }
static void openTxtDialog(){ if(g_rendering||g_fileDialogOpen)return; g_fileDialogOpen=TRUE; WCHAR buf[MAX_PATHX];memset(buf,0,sizeof(buf));OPENFILENAMEW of;memset(&of,0,sizeof(of));of.lStructSize=sizeof(of);of.hwndOwner=g_main;of.lpstrFilter=L"Rain Editor Xtreme project TXT\0*.txt\0All files\0*.*\0\0";of.nFilterIndex=1;of.lpstrFile=buf;of.nMaxFile=MAX_PATHX;of.lpstrTitle=L"Add TXT to render";of.lpstrDefExt=L"txt";of.Flags=OFN_EXPLORER|OFN_FILEMUSTEXIST|OFN_PATHMUSTEXIST|OFN_NOCHANGEDIR;BOOL ok=GetOpenFileNameW(&of);g_fileDialogOpen=FALSE;if(ok&&buf[0])addFile(buf); }
static void removeSelected(){if(g_rendering||g_selectedJob<0||g_selectedJob>=g_jobCount)return;for(int i=g_selectedJob;i<g_jobCount-1;i++)g_jobs[i]=g_jobs[i+1];g_jobCount--;if(g_selectedJob>=g_jobCount)g_selectedJob=g_jobCount-1;refreshRenderList();}

// ---- preview ---------------------------------------------------------------
static int parseSignedIntToken(const char*& p){while(*p==' '||*p=='\r'||*p=='\n'||*p=='\t')p++;int sg=1;if(*p=='-'){sg=-1;p++;}int v=0;while(*p>='0'&&*p<='9'){v=v*10+(*p-'0');p++;}return v*sg;}
static void unloadRuntimePreview(){for(int z=0;z<30;z++){if(g_runtimeDepth[z]){if(g_runtimeDepthLocked[z])pGdipBitmapUnlockBits? pGdipBitmapUnlockBits(g_runtimeDepth[z],&g_runtimeDepthBits[z]) : 0;GdipDisposeImage(g_runtimeDepth[z]);g_runtimeDepth[z]=0;}g_runtimeDepthLocked[z]=FALSE;memset(&g_runtimeDepthBits[z],0,sizeof(GpBitmapData));}if(g_runtimeSurface){if(g_runtimeSurfaceLocked)pGdipBitmapUnlockBits? pGdipBitmapUnlockBits(g_runtimeSurface,&g_runtimeSurfaceBits) : 0;GdipDisposeImage(g_runtimeSurface);g_runtimeSurface=0;}g_runtimeSurfaceLocked=FALSE;memset(&g_runtimeSurfaceBits,0,sizeof(g_runtimeSurfaceBits));if(g_runtimePalette){if(g_runtimePaletteLocked)pGdipBitmapUnlockBits? pGdipBitmapUnlockBits(g_runtimePalette,&g_runtimePaletteBits) : 0;GdipDisposeImage(g_runtimePalette);g_runtimePalette=0;}g_runtimePaletteLocked=FALSE;memset(&g_runtimePaletteBits,0,sizeof(g_runtimePaletteBits));g_runtimePaletteIndex=0;if(g_runtimeVolume){HeapFree(GetProcessHeap(),0,g_runtimeVolume);g_runtimeVolume=0;}g_runtimeW=g_runtimeH=0;g_runtimePreviewReady=FALSE;g_glVolumeDirty=TRUE;g_previewCamZ=-900.0f;g_previewZoom=1.0f;g_previewRotX=g_previewRotY=g_previewRotZ=0.0f;g_rotationGizmoVisible=FALSE;g_rotatingGizmo=FALSE;g_gizmoAxis=0;}
static void unloadPreview(){unloadRuntimePreview();if(g_previewFrame){HeapFree(GetProcessHeap(),0,g_previewFrame);g_previewFrame=0;g_previewFrameCapacity=0;g_previewFrameW=g_previewFrameH=0;}if(g_previewFinal){GdipDisposeImage(g_previewFinal);g_previewFinal=0;}for(int i=0;i<30;i++){if(g_previewLayers[i]){GdipDisposeImage(g_previewLayers[i]);g_previewLayers[i]=0;}}g_previewLayerCount=0;g_panX=g_panY=0;}
static void scanPreviews(){g_previewCount=0;WCHAR capRoot[MAX_PATHX],pattern[MAX_PATHX];joinPath(capRoot,MAX_PATHX,g_exporterRoot,L"captures");joinPath(pattern,MAX_PATHX,capRoot,L"*");WIN32_FIND_DATAW fd;HANDLE h=FindFirstFileW(pattern,&fd);if(h!=INVALID_HANDLE_VALUE){do{if((fd.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY)&&fd.cFileName[0]!='.'&&g_previewCount<512){PreviewItem* p=&g_previews[g_previewCount++];memset(p,0,sizeof(*p));WCHAR tmp[260];getStemRegion(fd.cFileName,tmp,260,p->region,32);wcpy(p->room,fd.cFileName,260);joinPath(p->dir,MAX_PATHX,capRoot,fd.cFileName);}}while(FindNextFileW(h,&fd));FindClose(h);}for(int i=0;i<g_previewCount;i++)for(int j=i+1;j<g_previewCount;j++){int c=wcmpci(g_previews[i].region,g_previews[j].region);if(c>0||(c==0&&wcmpci(g_previews[i].room,g_previews[j].room)>0)){PreviewItem t=g_previews[i];g_previews[i]=g_previews[j];g_previews[j]=t;}}}
static void populatePreviewList(){g_filteredCount=0;for(int i=0;i<g_previewCount;i++){if(!wcontainsci(g_previews[i].room,g_previewFilter)&&!wcontainsci(g_previews[i].region,g_previewFilter))continue;g_filteredMap[g_filteredCount++]=i;}if(g_selectedPreview>=g_filteredCount)g_selectedPreview=-1;g_previewScroll=0;if(g_main)InvalidateRect(g_main,0,FALSE);}
static BOOL loadRuntimePalette(int pal){
    WCHAR num[24],fn[64],base[MAX_PATHX],path[MAX_PATHX];intToW(pal,num,24);wcpy(fn,L"palette",64);wcat(fn,num,64);wcat(fn,L".png",64);
    if(g_voxelsFolder[0]){wcpy(base,g_voxelsFolder,MAX_PATHX);WCHAR* slash=wlast(base,'\\');if(slash){*slash=0;joinPath(path,MAX_PATHX,base,L"palettes");joinPath(path,MAX_PATHX,path,fn);if(pathExists(path))goto found;}}
    wcpy(base,L"C:\\Program Files (x86)\\Steam\\steamapps\\common\\Rain World\\RainWorld_Data\\StreamingAssets\\palettes",MAX_PATHX);joinPath(path,MAX_PATHX,base,fn);if(pathExists(path))goto found;
    return FALSE;
found:
    GpRect pr={0,0,32,16};if(GdipLoadImageFromFile(path,&g_runtimePalette)!=0)return FALSE;if(pGdipBitmapLockBits(g_runtimePalette,&pr,ImageLockModeRead,PixelFormat32bppARGB,&g_runtimePaletteBits)!=0){GdipDisposeImage(g_runtimePalette);g_runtimePalette=0;return FALSE;}g_runtimePaletteLocked=TRUE;g_runtimePaletteIndex=pal;return TRUE;
}
static BOOL readRuntimePreview(const WCHAR* roomDir){if(!resolveRuntimePreviewApis())return FALSE;WCHAR root[MAX_PATHX],meta[MAX_PATHX],occ[MAX_PATHX];joinPath(root,MAX_PATHX,roomDir,L"runtime_preview");joinPath(meta,MAX_PATHX,root,L"meta.txt");joinPath(occ,MAX_PATHX,root,L"occupancy.raw");if(!pathExists(meta)||!pathExists(occ))return FALSE;HANDLE f=CreateFileW(meta,GENERIC_READ,FILE_SHARE_READ,0,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,0);if(f==INVALID_HANDLE_VALUE)return FALSE;char mb[512];DWORD got=0;BOOL ok=ReadFile(f,mb,sizeof(mb)-1,&got,0);CloseHandle(f);if(!ok||got==0)return FALSE;mb[got]=0;char* q=mb;while(*q&&*q!='\n')q++;if(*q)q++;const char* cp=q;int W=parseSignedIntToken(cp),H=parseSignedIntToken(cp),OX=parseSignedIntToken(cp),OY=parseSignedIntToken(cp),D=parseSignedIntToken(cp);while(*cp&&*cp!='\n')cp++;if(*cp)cp++;int PAL=parseSignedIntToken(cp);if(W<=0||H<=0||D!=30)return FALSE;SIZE_T vs=(SIZE_T)W*H*30u;BYTE* vol=(BYTE*)HeapAlloc(GetProcessHeap(),0,vs);if(!vol)return FALSE;f=CreateFileW(occ,GENERIC_READ,FILE_SHARE_READ,0,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,0);if(f==INVALID_HANDLE_VALUE){HeapFree(GetProcessHeap(),0,vol);return FALSE;}SIZE_T pos=0;while(pos<vs){DWORD want=(DWORD)((vs-pos)>16777216u?16777216u:(vs-pos));DWORD n=0;if(!ReadFile(f,vol+pos,want,&n,0)||!n)break;pos+=n;}CloseHandle(f);if(pos!=vs){HeapFree(GetProcessHeap(),0,vol);return FALSE;}GpRect rr={0,0,W,H};WCHAR fp[MAX_PATHX];joinPath(fp,MAX_PATHX,root,L"surface.png");if(GdipLoadImageFromFile(fp,&g_runtimeSurface)!=0||pGdipBitmapLockBits(g_runtimeSurface,&rr,ImageLockModeRead,PixelFormat32bppARGB,&g_runtimeSurfaceBits)!=0){if(g_runtimeSurface){GdipDisposeImage(g_runtimeSurface);g_runtimeSurface=0;}HeapFree(GetProcessHeap(),0,vol);return FALSE;}g_runtimeSurfaceLocked=TRUE;for(int z=0;z<30;z++){WCHAR fn[64],num[16];intToW(z,num,16);wcpy(fn,L"depth_",64);if(z<10)wcat(fn,L"0",64);wcat(fn,num,64);wcat(fn,L".png",64);joinPath(fp,MAX_PATHX,root,fn);if(GdipLoadImageFromFile(fp,&g_runtimeDepth[z])!=0||pGdipBitmapLockBits(g_runtimeDepth[z],&rr,ImageLockModeRead,PixelFormat32bppARGB,&g_runtimeDepthBits[z])!=0){unloadRuntimePreview();HeapFree(GetProcessHeap(),0,vol);return FALSE;}g_runtimeDepthLocked[z]=TRUE;}g_runtimeVolume=vol;g_runtimeW=W;g_runtimeH=H;g_runtimeOX=OX;g_runtimeOY=OY;loadRuntimePalette(PAL);g_previewCamX=(float)OX;g_previewCamY=(float)OY;g_previewCamZ=-900.0f;g_previewZoom=1.0f;g_runtimePreviewReady=TRUE;g_glVolumeDirty=TRUE;return TRUE;}
static void loadPreviewIndex(int idx){unloadPreview();g_previewZoom=1.0f;if(idx<0||idx>=g_previewCount)return;WCHAR cam[MAX_PATHX],p[MAX_PATHX];joinPath(cam,MAX_PATHX,g_previews[idx].dir,L"camera_00");joinPath(p,MAX_PATHX,cam,L"official_final.png");if(pathExists(p))GdipLoadImageFromFile(p,&g_previewFinal);readRuntimePreview(g_previews[idx].dir);if(!g_runtimePreviewReady){for(int z=0;z<30;z++){WCHAR fn[64],num[16];intToW(z,num,16);wcpy(fn,L"game_projected_",64);if(z<10)wcat(fn,L"0",64);wcat(fn,num,64);wcat(fn,L".png",64);joinPath(p,MAX_PATHX,cam,fn);if(!pathExists(p)){wcpy(fn,L"projected_",64);if(z<10)wcat(fn,L"0",64);wcat(fn,num,64);wcat(fn,L".png",64);joinPath(p,MAX_PATHX,cam,fn);}if(pathExists(p)&&GdipLoadImageFromFile(p,&g_previewLayers[z])==0)g_previewLayerCount++;}}InvalidateRect(g_previewCanvas,0,FALSE);}
static BYTE* imgPixel(GpBitmapData* b,int x,int y,int H){if(!b||!b->Scan0)return 0;int py=H-1-y;if(py<0||py>=H)return 0;return (BYTE*)b->Scan0+(LONG_PTR)b->Stride*py+x*4;}
static int depthCode(const BYTE* c){if(!c)return-1;int r=c[2];if(c[3]==0||r==0||r==255||r>180)return-1;if(r>90)r-=90;return(r-1)%30;}
static BOOL specialFront(const BYTE* c){if(!c||!c[3])return FALSE;int r=c[2],g=c[1];return(r>=181&&r<=253)||((r==0||r==255)&&(g==8||g==9||g==10));}
static DWORD colorOf(const BYTE* c){return(!c||!c[3])?0:(((DWORD)c[3]<<24)|((DWORD)c[2]<<16)|((DWORD)c[1]<<8)|c[0]);}
static BYTE* palettePixel(int x,int runtimeY){if(!g_runtimePaletteLocked||x<0||x>=32||runtimeY<0||runtimeY>=8)return 0;return imgPixel(&g_runtimePaletteBits,x,runtimeY+8,16);}
static DWORD rgbPack(float r,float g,float b){int R=(int)(r*255.0f+0.5f),G=(int)(g*255.0f+0.5f),B=(int)(b*255.0f+0.5f);if(R<0)R=0;if(R>255)R=255;if(G<0)G=0;if(G>255)G=255;if(B<0)B=0;if(B>255)B=255;return 0xFF000000u|((DWORD)R<<16)|((DWORD)G<<8)|(DWORD)B;}
static DWORD decodeLevelColor(const BYTE* c){if(!c||!c[3])return 0;if(!g_runtimePaletteLocked)return colorOf(c);int r=c[2],g=c[1],b=c[0];BYTE* bg=palettePixel(0,7);if(r==255&&g==255&&b==255){return bg?0xFF000000u|((DWORD)bg[2]<<16)|((DWORD)bg[1]<<8)|bg[0]:0xFF000000u;}if(r<=0)return colorOf(c);int num=r;float lit=1.0f;if(num>90){num-=90;lit=0.0f;}if(num<1)num=1;if(num>90)num=90;int py=(num-1)/30;int px=(num-1)%30;BYTE* a=palettePixel(px,py+3);BYTE* d=palettePixel(px,py);BYTE* fog=palettePixel(1,7);BYTE* fogAmt=palettePixel(9,7);if(!a||!d||!fog||!fogAmt)return colorOf(c);float ar=a[2]/255.0f,ag=a[1]/255.0f,ab=a[0]/255.0f,dr=d[2]/255.0f,dg=d[1]/255.0f,db=d[0]/255.0f;float rr=ar+(dr-ar)*lit,gg=ag+(dg-ag)*lit,bb=ab+(db-ab)*lit;float ft=(float)px*(1.0f-fogAmt[2]/255.0f)/30.0f;rr+=((fog[2]/255.0f)-rr)*ft;gg+=((fog[1]/255.0f)-gg)*ft;bb+=((fog[0]/255.0f)-bb)*ft;return rgbPack(rr,gg,bb);}
static DWORD exactColor(int x,int y,int z){if(x<0||y<0||z<0||x>=g_runtimeW||y>=g_runtimeH||z>=30)return 0;return decodeLevelColor(imgPixel(&g_runtimeDepthBits[z],x,y,g_runtimeH));}
static DWORD hitColor(int x,int y,int z,BYTE v){DWORD c=exactColor(x,y,z);if(c)return c;int lo=(z/10)*10,hi=lo+10;for(int d=1;d<10;d++){int a=z-d;if(a>=lo&&(c=exactColor(x,y,a)))return c;int b=z+d;if(b<hi&&(c=exactColor(x,y,b)))return c;}BYTE* s=imgPixel(&g_runtimeSurfaceBits,x,y,g_runtimeH);if((c=decodeLevelColor(s)))return c;if(v){int pal=v&3,eff=(v>>2)&3,ii=(v>>4)&15;if(!pal)return 0xFFFFFFFFu;BYTE r=(BYTE)((pal-1)*30+z+1);BYTE enc[4]={(BYTE)(ii*17),(BYTE)eff,r,255};return decodeLevelColor(enc);}return 0xFF0B0D10u;}
static DWORD voxelMaterialColor(BYTE v,int z){int pal=v&3,eff=(v>>2)&3,ii=(v>>4)&15;if(!pal)return 0xFFFFFFFFu;BYTE r=(BYTE)((pal-1)*30+z+1);BYTE enc[4]={(BYTE)(ii*17),(BYTE)eff,r,255};return decodeLevelColor(enc);}
static DWORD shadeFace(DWORD c,int axis){if(!c)return c;float k=axis==1?0.66f:(axis==2?0.78f:1.0f);BYTE a=(BYTE)(c>>24),r=(BYTE)(c>>16),g=(BYTE)(c>>8),b=(BYTE)c;r=(BYTE)(r*k);g=(BYTE)(g*k);b=(BYTE)(b*k);return ((DWORD)a<<24)|((DWORD)r<<16)|((DWORD)g<<8)|b;}

static void rotatePreviewVector(float& x,float& y,float& z);
static void* glExt(const char* n){void* p=wglGetProcAddress(n);return p;}
static BOOL loadGLFunctions(){
    pglCreateShader=(PFNGLCREATESHADERPROC)glExt("glCreateShader");pglShaderSource=(PFNGLSHADERSOURCEPROC)glExt("glShaderSource");pglCompileShader=(PFNGLCOMPILESHADERPROC)glExt("glCompileShader");pglGetShaderiv=(PFNGLGETSHADERIVPROC)glExt("glGetShaderiv");pglGetShaderInfoLog=(PFNGLGETSHADERINFOLOGPROC)glExt("glGetShaderInfoLog");
    pglCreateProgram=(PFNGLCREATEPROGRAMPROC)glExt("glCreateProgram");pglAttachShader=(PFNGLATTACHSHADERPROC)glExt("glAttachShader");pglLinkProgram=(PFNGLLINKPROGRAMPROC)glExt("glLinkProgram");pglGetProgramiv=(PFNGLGETPROGRAMIVPROC)glExt("glGetProgramiv");pglGetProgramInfoLog=(PFNGLGETPROGRAMINFOLOGPROC)glExt("glGetProgramInfoLog");pglUseProgram=(PFNGLUSEPROGRAMPROC)glExt("glUseProgram");
    pglGetUniformLocation=(PFNGLGETUNIFORMLOCATIONPROC)glExt("glGetUniformLocation");pglUniform1i=(PFNGLUNIFORM1IPROC)glExt("glUniform1i");pglUniform1f=(PFNGLUNIFORM1FPROC)glExt("glUniform1f");pglUniform2f=(PFNGLUNIFORM2FPROC)glExt("glUniform2f");pglUniform3f=(PFNGLUNIFORM3FPROC)glExt("glUniform3f");pglDeleteShader=(PFNGLDELETESHADERPROC)glExt("glDeleteShader");pglDeleteProgram=(PFNGLDELETEPROGRAMPROC)glExt("glDeleteProgram");
    return pglCreateShader&&pglShaderSource&&pglCompileShader&&pglGetShaderiv&&pglCreateProgram&&pglAttachShader&&pglLinkProgram&&pglGetProgramiv&&pglUseProgram&&pglGetUniformLocation&&pglUniform1i&&pglUniform1f&&pglUniform2f&&pglUniform3f;
}
static GLuint compileGLShader(GLenum type,const char* src){GLuint sh=pglCreateShader(type);if(!sh)return 0;const GLchar* a=(const GLchar*)src;pglShaderSource(sh,1,&a,0);pglCompileShader(sh);GLint ok=0;pglGetShaderiv(sh,GL_COMPILE_STATUS,&ok);if(!ok){if(pglDeleteShader)pglDeleteShader(sh);return 0;}return sh;}
static BOOL buildGLProgram(){
    const char* vs="#version 120\nvoid main(){gl_Position=ftransform();}\n";
    const char* fs=
    "#version 120\n"
    "uniform sampler2D uVol; uniform vec3 uDim; uniform vec3 uCam; uniform vec3 uRight; uniform vec3 uUp; uniform vec3 uForward; uniform vec2 uView; uniform float uZoom;\n"
    "float S(float v){return abs(v)>1e-6?v:(v<0.0?-1e-6:1e-6);}\n"
    "vec4 V(vec3 cc){int z=int(floor(cc.z));float col=float(z-5*(z/5));float row=float(z/5);vec2 ap=vec2(col*uDim.x+floor(cc.x),row*uDim.y+floor(cc.y));return texture2D(uVol,(ap+0.5)/vec2(uDim.x*5.0,uDim.y*6.0));}\n"
    "void main(){vec2 n=(gl_FragCoord.xy/uView-0.5)*2.0;float sx=n.x*700.0/uZoom;float sy=n.y*400.0/uZoom;vec3 rp=uForward*900.0+uRight*sx+uUp*sy;vec3 rd=vec3(rp.x,rp.y,rp.z*(30.0/128.0));vec3 ro=uCam;vec3 rs=vec3(S(rd.x),S(rd.y),S(rd.z));vec3 inv=1.0/rs;vec3 a=(vec3(0.0)-ro)*inv,b=(uDim-ro)*inv,mn=min(a,b),mx=max(a,b);float te=max(mn.x,max(mn.y,mn.z)),tx=min(mx.x,min(mx.y,mx.z));if(tx<max(te,0.0)){gl_FragColor=vec4(0.043,0.051,0.063,1.0);return;}float t=max(te,0.0)+0.00001;vec3 p=ro+rd*t;p=clamp(p,vec3(0.00001),uDim-vec3(0.00001));ivec3 c=ivec3(floor(p));ivec3 st=ivec3(rd.x>=0.0?1:-1,rd.y>=0.0?1:-1,rd.z>=0.0?1:-1);vec3 nb=vec3(st.x>0?c.x+1:c.x,st.y>0?c.y+1:c.y,st.z>0?c.z+1:c.z);vec3 tm=vec3(t)+(nb-p)/rs,td=abs(1.0/rs);for(int i=0;i<1024;i++){if(c.x<0||c.y<0||c.z<0||c.x>=int(uDim.x)||c.y>=int(uDim.y)||c.z>=30)break;vec4 q=V(vec3(c));if(q.a>0.01){gl_FragColor=vec4(q.rgb,1.0);return;}if(tm.x<=tm.y&&tm.x<=tm.z){c.x+=st.x;tm.x+=td.x;}else if(tm.y<=tm.z){c.y+=st.y;tm.y+=td.y;}else{c.z+=st.z;tm.z+=td.z;}}gl_FragColor=vec4(0.043,0.051,0.063,1.0);}\n";
    GLuint a=compileGLShader(GL_VERTEX_SHADER,vs),b=compileGLShader(GL_FRAGMENT_SHADER,fs);if(!a||!b)return FALSE;GLuint pr=pglCreateProgram();pglAttachShader(pr,a);pglAttachShader(pr,b);pglLinkProgram(pr);GLint ok=0;pglGetProgramiv(pr,GL_LINK_STATUS,&ok);if(pglDeleteShader){pglDeleteShader(a);pglDeleteShader(b);}if(!ok){if(pglDeleteProgram)pglDeleteProgram(pr);return FALSE;}g_glProgram=pr;return TRUE;
}
static BOOL ensureGLContext(HWND h){if(g_glReady&&g_glWnd==h){wglMakeCurrent(g_glDC,g_glRC);return TRUE;}if(g_glRC)return FALSE;g_glDC=rexUserGetDC(h);if(!g_glDC)return FALSE;PIXELFORMATDESCRIPTOR p;memset(&p,0,sizeof(p));p.nSize=sizeof(p);p.nVersion=1;p.dwFlags=PFD_DRAW_TO_WINDOW|PFD_SUPPORT_OPENGL|PFD_DOUBLEBUFFER;p.iPixelType=PFD_TYPE_RGBA;p.cColorBits=32;p.cAlphaBits=8;p.iLayerType=PFD_MAIN_PLANE;int pf=ChoosePixelFormat(g_glDC,&p);if(!pf||!SetPixelFormat(g_glDC,pf,&p))return FALSE;g_glRC=wglCreateContext(g_glDC);if(!g_glRC||!wglMakeCurrent(g_glDC,g_glRC)||!loadGLFunctions()||!buildGLProgram())return FALSE;g_glWnd=h;g_glReady=TRUE;g_glVolumeDirty=TRUE;return TRUE;}
static void destroyGL(){if(g_glRC){wglMakeCurrent(g_glDC,g_glRC);if(g_glVolumeTex)glDeleteTextures(1,&g_glVolumeTex);g_glVolumeTex=0;if(g_glProgram&&pglDeleteProgram)pglDeleteProgram(g_glProgram);g_glProgram=0;wglMakeCurrent(0,0);wglDeleteContext(g_glRC);g_glRC=0;}if(g_glDC&&g_glWnd)rexUserReleaseDC(g_glWnd,g_glDC);g_glDC=0;g_glWnd=0;g_glReady=FALSE;g_glVolumeDirty=TRUE;}
static BOOL uploadGLVolume(){if(!g_glReady||!g_runtimePreviewReady||!g_runtimeVolume)return FALSE;SIZE_T aw=(SIZE_T)g_runtimeW*5u,ah=(SIZE_T)g_runtimeH*6u,count=aw*ah;BYTE* px=(BYTE*)HeapAlloc(GetProcessHeap(),0,count*4u);if(!px)return FALSE;memset(px,0,count*4u);SIZE_T plane=(SIZE_T)g_runtimeW*g_runtimeH;for(int z=0;z<30;z++){int ox=(z%5)*g_runtimeW,oy=(z/5)*g_runtimeH;for(int y=0;y<g_runtimeH;y++){SIZE_T base=(SIZE_T)(oy+y)*aw+ox;SIZE_T vi=(SIZE_T)z*plane+(SIZE_T)y*g_runtimeW;for(int x=0;x<g_runtimeW;x++){BYTE v=g_runtimeVolume[vi+x];if((v&3)==0)continue;DWORD c=hitColor(x,y,z,v);BYTE* d=px+(base+x)*4u;d[0]=(BYTE)((c>>16)&255);d[1]=(BYTE)((c>>8)&255);d[2]=(BYTE)(c&255);d[3]=255;}}}if(!g_glVolumeTex)glGenTextures(1,&g_glVolumeTex);glBindTexture(GL_TEXTURE_2D,g_glVolumeTex);glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_MIN_FILTER,GL_NEAREST);glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_MAG_FILTER,GL_NEAREST);glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_WRAP_S,GL_CLAMP_TO_EDGE);glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_WRAP_T,GL_CLAMP_TO_EDGE);glTexImage2D(GL_TEXTURE_2D,0,GL_RGBA8,(GLsizei)aw,(GLsizei)ah,0,GL_RGBA,GL_UNSIGNED_BYTE,px);HeapFree(GetProcessHeap(),0,px);g_glAtlasW=(int)aw;g_glAtlasH=(int)ah;g_glVolumeDirty=FALSE;return TRUE;}
static void previewBasis(float& rx,float& ry,float& rz,float& ux,float& uy,float& uz,float& fx,float& fy,float& fz){rx=1;ry=0;rz=0;ux=0;uy=1;uz=0;fx=0;fy=0;fz=1;rotatePreviewVector(rx,ry,rz);rotatePreviewVector(ux,uy,uz);rotatePreviewVector(fx,fy,fz);}
static BOOL drawGPUPreview(HWND h,const RECT& r){if(!ensureGLContext(h))return FALSE;if(g_glVolumeDirty&&!uploadGLVolume())return FALSE;wglMakeCurrent(g_glDC,g_glRC);int w=r.right-r.left,hg=r.bottom-r.top;if(w<1||hg<1)return TRUE;glViewport(0,0,w,hg);glClearColor(0.043f,0.051f,0.063f,1.0f);glClear(GL_COLOR_BUFFER_BIT);pglUseProgram(g_glProgram);glBindTexture(GL_TEXTURE_2D,g_glVolumeTex);pglUniform1i(pglGetUniformLocation(g_glProgram,"uVol"),0);pglUniform3f(pglGetUniformLocation(g_glProgram,"uDim"),(float)g_runtimeW,(float)g_runtimeH,30.0f);float camx=g_previewCamX+700.0f-g_runtimeOX,camy=g_previewCamY+400.0f-g_runtimeOY,camz=(g_previewCamZ+(128.0f/6.0f))*(30.0f/128.0f);pglUniform3f(pglGetUniformLocation(g_glProgram,"uCam"),camx,camy,camz);float rx,ry,rz,ux,uy,uz,fx,fy,fz;previewBasis(rx,ry,rz,ux,uy,uz,fx,fy,fz);pglUniform3f(pglGetUniformLocation(g_glProgram,"uRight"),rx,ry,rz);pglUniform3f(pglGetUniformLocation(g_glProgram,"uUp"),ux,uy,uz);pglUniform3f(pglGetUniformLocation(g_glProgram,"uForward"),fx,fy,fz);pglUniform2f(pglGetUniformLocation(g_glProgram,"uView"),(float)w,(float)hg);pglUniform1f(pglGetUniformLocation(g_glProgram,"uZoom"),g_previewZoom);glBegin(GL_QUADS);glVertex2f(-1,-1);glVertex2f(1,-1);glVertex2f(1,1);glVertex2f(-1,1);glEnd();pglUseProgram(0);SwapBuffers(g_glDC);return TRUE;}

static float fmn(float a,float b){return a<b?a:b;}static float fmx(float a,float b){return a>b?a:b;}static float fab(float a){return a<0?-a:a;}static float safe(float v){return fab(v)>0.000001f?v:(v<0?-0.000001f:0.000001f);}
static float wrapDeg(float a){while(a>=180.0f)a-=360.0f;while(a<-180.0f)a+=360.0f;return a;}
static float wrapPi(float a){const float PI=3.14159265358979323846f,T=6.28318530717958647692f;while(a>PI)a-=T;while(a<-PI)a+=T;return a;}
static float sinFast(float a){a=wrapPi(a);float a2=a*a;return a*(1.0f-a2*(1.0f/6.0f)+a2*a2*(1.0f/120.0f)-a2*a2*a2*(1.0f/5040.0f));}
static float cosFast(float a){a=wrapPi(a);float a2=a*a;return 1.0f-a2*0.5f+a2*a2*(1.0f/24.0f)-a2*a2*a2*(1.0f/720.0f);}
static void rotatePreviewVector(float& x,float& y,float& z){const float k=0.01745329251994329577f;float c,s,t;c=cosFast(g_previewRotX*k);s=sinFast(g_previewRotX*k);t=y*c-z*s;z=y*s+z*c;y=t;c=cosFast(g_previewRotY*k);s=sinFast(g_previewRotY*k);t=x*c+z*s;z=-x*s+z*c;x=t;c=cosFast(g_previewRotZ*k);s=sinFast(g_previewRotZ*k);t=x*c-y*s;y=x*s+y*c;x=t;}
static void movePreviewCameraLocal(float lx,float ly,float lz){float x=lx,y=ly,z=lz;rotatePreviewVector(x,y,z);g_previewCamX+=x;g_previewCamY+=y;g_previewCamZ+=z;if(g_previewCamZ<-6000.0f)g_previewCamZ=-6000.0f;if(g_previewCamZ>6000.0f)g_previewCamZ=6000.0f;}
static BOOL handlePreviewWasd(WPARAM w){if(!g_preRender||!g_runtimePreviewReady)return FALSE;const float step=34.0f;if(w=='W')movePreviewCameraLocal(0.0f,0.0f,step);else if(w=='S')movePreviewCameraLocal(0.0f,0.0f,-step);else if(w=='A')movePreviewCameraLocal(-step,0.0f,0.0f);else if(w=='D')movePreviewCameraLocal(step,0.0f,0.0f);else return FALSE;InvalidateRect(g_previewCanvas,0,FALSE);return TRUE;}
static int gizmoHitAxis(int x,int y){if(!g_rotationGizmoVisible)return 0;int dx=x-g_gizmoX,dy=y-g_gizmoY;if(absi(dx)>64||absi(dy)>64)return 0;int zerr=absi(dx*dx+dy*dy-54*54);int xerr=absi(dx*dx*9+dy*dy-54*54);int yerr=absi(dx*dx+dy*dy*9-54*54);int best=zerr,axis=3;if(xerr<best){best=xerr;axis=1;}if(yerr<best){best=yerr;axis=2;}return best<720?axis:0;}
static void drawGizmoRing(HDC dc,int axis){COLORREF col=axis==1?RGBX(235,82,82):axis==2?RGBX(88,220,120):RGBX(84,145,240);HPEN p=CreatePen(0,axis==g_gizmoAxis?3:2,col);HPEN old=(HPEN)SelectObject(dc,p);POINT prev={0,0};for(int i=0;i<=48;i++){float a=(6.28318530717958647692f*i)/48.0f,ca=cosFast(a),sa=sinFast(a);int x,y;if(axis==1){x=g_gizmoX+(int)(18.0f*ca);y=g_gizmoY+(int)(54.0f*sa);}else if(axis==2){x=g_gizmoX+(int)(54.0f*ca);y=g_gizmoY+(int)(18.0f*sa);}else{x=g_gizmoX+(int)(54.0f*ca);y=g_gizmoY+(int)(54.0f*sa);}if(i==0)MoveToEx(dc,x,y,&prev);else LineTo(dc,x,y);}SelectObject(dc,old);DeleteObject(p);}
static void drawRotationGizmo(HDC dc){if(!g_rotationGizmoVisible)return;drawGizmoRing(dc,3);drawGizmoRing(dc,1);drawGizmoRing(dc,2);SetBkMode(dc,TRANSPARENT);SelectObject(dc,g_font10);RECT r={g_gizmoX-80,g_gizmoY+62,g_gizmoX+220,g_gizmoY+86};WCHAR txt[160]=L"X ";WCHAR n[32];intToW((int)g_previewRotX,n,32);wcat(txt,n,160);wcat(txt,L"°   Y ",160);intToW((int)g_previewRotY,n,32);wcat(txt,n,160);wcat(txt,L"°   Z ",160);intToW((int)g_previewRotZ,n,32);wcat(txt,n,160);wcat(txt,L"°   Zoom ",160);int zoomPct=(int)(g_previewZoom*100.0f+0.5f);intToW(zoomPct,n,32);wcat(txt,n,160);wcat(txt,L"%",160);SetTextColor(dc,C_TEXT);DrawTextW(dc,txt,-1,&r,0);}

static DWORD traceRay(float sx,float sy){const float th=128.0f,play=1.0f/6.0f,zscale=30.0f/128.0f;const float d=g_previewFocalDepth;float rox=g_previewCamX+700.0f-g_runtimeOX,roy=g_previewCamY+400.0f-g_runtimeOY,roz=(g_previewCamZ+play*th)*zscale;float rdx=sx-700.0f,rdy=sy-400.0f,rdz=d;rotatePreviewVector(rdx,rdy,rdz);rdz*=zscale;float rsx=safe(rdx),rsy=safe(rdy),rsz=safe(rdz);float ax=-rox/rsx,bx=(g_runtimeW-rox)/rsx,ay=-roy/rsy,by=(g_runtimeH-roy)/rsy,az=-roz/rsz,bz=(30-roz)/rsz;float mnx=fmn(ax,bx),mny=fmn(ay,by),mnz=fmn(az,bz),mxx=fmx(ax,bx),mxy=fmx(ay,by),mxz=fmx(az,bz);float te=fmx(mnx,fmx(mny,mnz)),tx=fmn(mxx,fmn(mxy,mxz));if(tx<fmx(te,0))return 0xFF0B0D10u;int faceAxis=(te==mnx)?1:((te==mny)?2:3);float t=fmx(te,0)+0.00001f,px=rox+rdx*t,py=roy+rdy*t,pz=roz+rdz*t;if(px<0)px=0;if(py<0)py=0;if(pz<0)pz=0;if(px>g_runtimeW-0.00001f)px=g_runtimeW-0.00001f;if(py>g_runtimeH-0.00001f)py=g_runtimeH-0.00001f;if(pz>29.99999f)pz=29.99999f;int cx=(int)px,cy=(int)py,cz=(int)pz,stx=rdx>=0?1:-1,sty=rdy>=0?1:-1,stz=rdz>=0?1:-1;float tmx=t+((stx>0?cx+1:cx)-px)/rsx,tmy=t+((sty>0?cy+1:cy)-py)/rsy,tmz=t+((stz>0?cz+1:cz)-pz)/rsz,tdx=fab(1/rsx),tdy=fab(1/rsy),tdz=fab(1/rsz);SIZE_T plane=(SIZE_T)g_runtimeW*g_runtimeH;for(int n=0;n<1024;n++){if(cx<0||cy<0||cz<0||cx>=g_runtimeW||cy>=g_runtimeH||cz>=30)break;BYTE v=g_runtimeVolume[(SIZE_T)cz*plane+(SIZE_T)cy*g_runtimeW+cx];BOOL solid=((v&3)!=0);DWORD ex=exactColor(cx,cy,cz);BYTE* surf=imgPixel(&g_runtimeSurfaceBits,cx,cy,g_runtimeH);if(solid){DWORD vc;if(faceAxis==3){vc=ex?ex:hitColor(cx,cy,cz,v);}else{vc=voxelMaterialColor(v,cz);if(!vc)vc=hitColor(cx,cy,cz,v);}return shadeFace(vc,faceAxis);}if(ex)return ex;if(surf&&depthCode(surf)==cz&&((surf[1]&8)==0)&&!specialFront(surf))return decodeLevelColor(surf);if(tmx<=tmy&&tmx<=tmz){cx+=stx;tmx+=tdx;faceAxis=1;}else if(tmy<=tmz){cy+=sty;tmy+=tdy;faceAxis=2;}else{cz+=stz;tmz+=tdz;faceAxis=3;}}return 0xFF0B0D10u;}
static void drawRuntimePreview(HDC dc,const RECT& r){
    int pad=18,aw=maxi(1,r.right-2*pad),ah=maxi(1,r.bottom-2*pad),rw=aw,rh=(aw*800)/1400;
    if(rh>ah){rh=ah;rw=(ah*1400)/800;}
    float zoom=g_previewZoom<0.10f?0.10f:(g_previewZoom>8.0f?8.0f:g_previewZoom);
    SIZE_T count=(SIZE_T)rw*rh;
    if(!g_previewFrame||g_previewFrameCapacity<count){
        if(g_previewFrame)HeapFree(GetProcessHeap(),0,g_previewFrame);
        g_previewFrame=(DWORD*)HeapAlloc(GetProcessHeap(),0,count*4);
        if(!g_previewFrame){g_previewFrameCapacity=0;return;}
        g_previewFrameCapacity=count;
    }
    DWORD* pix=g_previewFrame;
    /* Render the complete frame before touching the visible HDC.  This keeps the
       previous frame on screen while raymarching instead of flashing the canvas. */
    for(int y=0;y<rh;y++){
        float ny=0.5f-(((float)y+0.5f)/(float)rh);
        float sy=400.0f+ny*(800.0f/zoom);
        for(int x=0;x<rw;x++){
            float nx=(((float)x+0.5f)/(float)rw)-0.5f;
            float sx=700.0f+nx*(1400.0f/zoom);
            pix[(SIZE_T)y*rw+x]=traceRay(sx,sy);
        }
    }
    g_previewFrameW=rw;g_previewFrameH=rh;
    HBRUSH bg=CreateSolidBrush(RGBX(11,13,16));
    FillRect(dc,&r,bg);
    DeleteObject(bg);
    BITMAPINFO bi;memset(&bi,0,sizeof(bi));
    bi.bmiHeader.biSize=sizeof(BITMAPINFOHEADER);bi.bmiHeader.biWidth=rw;bi.bmiHeader.biHeight=-rh;
    bi.bmiHeader.biPlanes=1;bi.bmiHeader.biBitCount=32;bi.bmiHeader.biCompression=BI_RGB;
    if(pStretchDIBits)pStretchDIBits(dc,(r.right-rw)/2,(r.bottom-rh)/2,rw,rh,0,0,rw,rh,pix,&bi,DIB_RGB_COLORS,SRCCOPY);
}

// ---- external render worker -----------------------------------------------
static void writeStartup(const char* text){if(!g_startupLogPath[0])return;WCHAR w[256];utf8ToW(text?text:"unknown",w,256);trimW(w);WritePrivateProfileStringW(L"startup",L"state",w,g_startupLogPath);}
static void updateBars(){if(g_main)InvalidateRect(g_main,0,FALSE);}
static int stageIndexA(const char* n){if(acontainsci(n,"Preparing exporter"))return 0;if(acontainsci(n,"Building exporter"))return 1;if(acontainsci(n,"Checking dependencies"))return 2;if(acontainsci(n,"Verifying exporter"))return 3;if(acontainsci(n,"Preparing Drizzle render"))return 4;if(acontainsci(n,"Rendering room in Drizzle"))return 5;if(acontainsci(n,"Processing depth layers"))return 6;if(acontainsci(n,"Verifying capture"))return 7;if(acontainsci(n,"Game-style pre-render"))return 8;if(acontainsci(n,"Packing voxel room"))return 9;if(acontainsci(n,"Finalizing output"))return 10;return 0;}
static void recomputeOverallProgress(){
    if(g_jobCount<=0){g_overallProgress=0;return;}
    int sum=0;for(int i=0;i<g_jobCount;i++)sum+=clampiEarly(g_jobs[i].roomProgress,0,100);
    g_overallProgress=sum/g_jobCount;
}
static void scanRenderLog(int idx){
    if(idx<0||idx>=g_jobCount||!g_jobs[idx].logPath[0])return;
    HANDLE f=CreateFileW(g_jobs[idx].logPath,GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE,0,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,0);
    if(f==INVALID_HANDLE_VALUE)return;
    char buf[4096],line[8192];int ln=0;DWORD got=0;int latestStage=0,latestCur=0,latestTotal=1;BOOL saw=FALSE;WCHAR latestName[256]=L"",latestDetail[256]=L"";
    while(ReadFile(f,buf,sizeof(buf),&got,0)&&got){for(DWORD i=0;i<got;i++){char c=buf[i];if(c=='\r')continue;if(c=='\n'){line[ln]=0;if(acontainsci(line,"[RVE_STEP] ")){char* payload=0;for(int k=0;line[k];k++){if(line[k]==']'&&line[k+1]==' '){payload=line+k+2;break;}}if(payload){char* a=payload;char* b=0;char* d=0;char* e=0;for(char* z=a;*z;z++)if(*z=='|'){*z=0;b=z+1;break;}if(b)for(char* z=b;*z;z++)if(*z=='|'){*z=0;d=z+1;break;}if(d)for(char* z=d;*z;z++)if(*z=='|'){*z=0;e=z+1;break;}if(b&&d){latestCur=parseIntA(b);latestTotal=parseIntA(d);if(latestTotal<=0)latestTotal=1;latestStage=stageIndexA(a);utf8ToW(a,latestName,256);utf8ToW(e?e:"",latestDetail,256);saw=TRUE;}}}ln=0;}else if(ln<(int)sizeof(line)-2)line[ln++]=c;}}
    CloseHandle(f);if(!saw)return;
    int lp=(latestCur*100)/latestTotal;lp=clampiEarly(lp,0,100);
    g_jobs[idx].stepProgress=lp;g_jobs[idx].roomProgress=clampiEarly((latestStage*100+lp)/11,0,100);
    // The footer follows the most recently parsed active room while overall remains aggregate.
    g_currentJob=idx;g_stepCurrent=latestCur;g_stepTotal=latestTotal;g_stepProgress=lp;g_roomProgress=g_jobs[idx].roomProgress;
    wcpy(g_status,latestName,256);wcpy(g_stepDetail,latestDetail,256);recomputeOverallProgress();updateBars();
}
static void buildJobLogPath(int idx,WCHAR* out,int cap){WCHAR n[32],name[96];intToW(idx,n,32);wcpy(name,L"studio_render_",96);wcat(name,n,96);wcat(name,L".log",96);joinPath(out,cap,g_appDir,name);}
static BOOL launchRenderJob(int idx){
    if(idx<0||idx>=g_jobCount||g_jobs[idx].process)return FALSE;
    computeOutput(&g_jobs[idx]);ensureJobOutputDir(&g_jobs[idx]);
    WCHAR worker[MAX_PATHX];joinPath(worker,MAX_PATHX,g_appDir,L"StudioRenderWorker.bat");
    if(!pathExists(worker)){MessageBoxW(g_main,L"StudioRenderWorker.bat is missing.",L"Rain Editor Xtreme",MB_OK|MB_ICONERROR);return FALSE;}
    buildJobLogPath(idx,g_jobs[idx].logPath,MAX_PATHX);
    WCHAR cmd[8192];wcpy(cmd,L"cmd.exe /D /S /C \"\"",8192);wcat(cmd,worker,8192);wcat(cmd,L"\" \"",8192);wcat(cmd,g_jobs[idx].path,8192);wcat(cmd,L"\" \"",8192);wcat(cmd,g_jobs[idx].output,8192);wcat(cmd,L"\" > \"",8192);wcat(cmd,g_jobs[idx].logPath,8192);wcat(cmd,L"\" 2>&1\"",8192);
    STARTUPINFOW si;memset(&si,0,sizeof(si));si.cb=sizeof(si);PROCESS_INFORMATION pi;memset(&pi,0,sizeof(pi));
    BOOL ok=CreateProcessW(0,cmd,0,0,FALSE,CREATE_NO_WINDOW,0,g_appDir,&si,&pi);if(!ok)return FALSE;
    if(pi.hThread)CloseHandle(pi.hThread);g_jobs[idx].process=pi.hProcess;g_activeRenders++;
    wcpy(g_jobs[idx].status,L"Rendering",96);g_jobs[idx].elapsedMs=0;g_jobs[idx].stepProgress=0;g_jobs[idx].roomProgress=0;
    refreshRenderList();wcpy(g_status,L"Preparing exporter",256);wcpy(g_stepDetail,L"Starting",256);recomputeOverallProgress();updateBars();return TRUE;
}
static void launchWaitingJobs(){
    int limit=clampiEarly(g_simultaneousRoomRenderThreads,1,g_maxRoomRenderThreads);
    while(g_renderIndex<g_jobCount&&g_activeRenders<limit){
        int idx=g_renderIndex++;
        if(!launchRenderJob(idx)){wcpy(g_jobs[idx].status,L"Failed to start",96);g_jobs[idx].roomProgress=100;g_renderCompleted++;g_renderHadFailure=TRUE;}
    }
}
static void finishRenderQueue(BOOL failed){
    for(int i=0;i<g_jobCount;i++){if(g_jobs[i].process){CloseHandle(g_jobs[i].process);g_jobs[i].process=0;}}
    g_activeRenders=0;g_rendering=FALSE;KillTimer(g_main,77);
    if(failed){wcpy(g_status,L"Render queue complete with failures",256);wcpy(g_stepDetail,L"Check studio_render_*.log",256);}else{wcpy(g_status,L"Complete",256);wcpy(g_stepDetail,L"All renders complete",256);g_stepProgress=100;g_roomProgress=100;g_overallProgress=100;g_stepCurrent=1;g_stepTotal=1;}
    refreshRenderList();updateBars();scanPreviews();populatePreviewList();if(g_main)InvalidateRect(g_main,0,FALSE);
}
static void pollRender(){
    if(!g_rendering)return;
    for(int i=0;i<g_jobCount;i++){
        HANDLE p=g_jobs[i].process;if(!p)continue;
        scanRenderLog(i);DWORD ec=STILL_ACTIVE;if(!GetExitCodeProcess(p,&ec))continue;
        if(ec==STILL_ACTIVE){g_jobs[i].elapsedMs+=250;continue;}
        CloseHandle(p);g_jobs[i].process=0;g_activeRenders--;g_renderCompleted++;g_jobs[i].roomProgress=100;
        if(ec!=0){wcpy(g_jobs[i].status,L"Failed",96);g_renderHadFailure=TRUE;}else wcpy(g_jobs[i].status,L"Done",96);
    }
    recomputeOverallProgress();launchWaitingJobs();refreshRenderList();
    if(g_renderCompleted>=g_jobCount&&g_activeRenders==0){finishRenderQueue(g_renderHadFailure);return;}
    if(g_main)InvalidateRect(g_main,0,FALSE);
}
static void startRendering(){
    if(g_rendering||g_jobCount<=0)return;
    g_rendering=TRUE;g_renderIndex=0;g_activeRenders=0;g_renderCompleted=0;g_renderHadFailure=FALSE;g_stepProgress=g_roomProgress=g_overallProgress=0;
    for(int i=0;i<g_jobCount;i++){wcpy(g_jobs[i].status,L"Waiting for render slot",96);g_jobs[i].elapsedMs=0;g_jobs[i].process=0;g_jobs[i].stepProgress=0;g_jobs[i].roomProgress=0;g_jobs[i].logPath[0]=0;}
    refreshRenderList();launchWaitingJobs();
    if(g_activeRenders==0&&g_renderCompleted>=g_jobCount){finishRenderQueue(TRUE);return;}
    SetTimer(g_main,77,250,0);if(g_main)InvalidateRect(g_main,0,FALSE);
}

// ---- UI --------------------------------------------------------------------
static HFONT makeFont(int px,int weight){ return CreateFontW(-px,0,0,0,weight,FALSE,FALSE,FALSE,DEFAULT_CHARSET,OUT_DEFAULT_PRECIS,CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,DEFAULT_PITCH|FF_DONTCARE,L"Segoe UI"); }
static void editorLoadInvalidate(){
    if(!g_main)return;RECT r;GetClientRect(g_main,&r);int w=560,hh=190;RECT q={(r.right-w)/2-4,(r.bottom-hh)/2-4,(r.right+w)/2+4,(r.bottom+hh)/2+4};InvalidateRect(g_main,&q,FALSE);
}
static BOOL __stdcall enumEditorWindowProc(HWND h,LPARAM l){
    DWORD pid=0;GetWindowThreadProcessId(h,&pid);if(pid==(DWORD)l&&IsWindowVisible(h)){g_editorWindowSeen=TRUE;return FALSE;}return TRUE;
}
static BOOL startEditorExecutable(){
    WCHAR exe[MAX_PATHX];
    if(!findEditorRuntime(g_appDir,exe,MAX_PATHX)||!isRealEditorExecutable(exe))return FALSE;
    WCHAR cmd[MAX_PATHX+32];cmd[0]=0;quoteArg(cmd,MAX_PATHX+32,exe);
    STARTUPINFOW si;memset(&si,0,sizeof(si));si.cb=sizeof(si);PROCESS_INFORMATION pi;memset(&pi,0,sizeof(pi));
    if(!CreateProcessW(exe,cmd,0,0,FALSE,0,0,g_appDir,&si,&pi)){MessageBoxW(g_main,L"Could not start the prebuilt REX Editor.",L"Rain Editor Xtreme",MB_OK|MB_ICONERROR);return FALSE;}
    if(pi.hThread)CloseHandle(pi.hThread);g_editorProcess=pi.hProcess;g_editorPid=pi.dwProcessId;g_editorWindowSeen=FALSE;
    g_editorLoadState=EDITOR_LOAD_WAIT_WINDOW;g_editorLoadProgress=86;wcpy(g_editorLoadStatus,L"Waiting for editor window...",256);editorLoadInvalidate();return TRUE;
}
// Dependency detection and unattended setup live in Studio, not in launcher BAT files.
// A helper PowerShell script performs actual version probes and verifies each installer.
static BOOL beginEditorDependencyCheck(BOOL sourcePresent){
    WCHAR ps[MAX_PATHX],script[MAX_PATHX],local[MAX_PATHX],logs[MAX_PATHX];
    if(!locatePowerShell(ps,MAX_PATHX))return FALSE;
    joinPath(script,MAX_PATHX,g_appDir,L"Tools\\CheckAndInstallDependencies.ps1");
    if(!pathExists(script))return FALSE;
    DWORD n=GetEnvironmentVariableW(L"LOCALAPPDATA",local,MAX_PATHX);
    if(!n||n>=MAX_PATHX)return FALSE;
    joinPath(logs,MAX_PATHX,local,L"REX\\Logs");ensureDirRecursive(logs);
    joinPath(g_editorDependencyResult,MAX_PATHX,logs,L"dependencies_result.ini");
    joinPath(g_editorDependencyLog,MAX_PATHX,logs,L"dependencies_setup.log");
    DeleteFileW(g_editorDependencyResult);
    WCHAR cmd[8192];wcpy(cmd,L"\"",8192);wcat(cmd,ps,8192);
    wcat(cmd,L"\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"",8192);
    wcat(cmd,script,8192);wcat(cmd,L"\" -ResultPath \"",8192);
    wcat(cmd,g_editorDependencyResult,8192);wcat(cmd,L"\" -LogPath \"",8192);
    wcat(cmd,g_editorDependencyLog,8192);wcat(cmd,L"\"",8192);
    STARTUPINFOW si;memset(&si,0,sizeof(si));si.cb=sizeof(si);
    PROCESS_INFORMATION pi;memset(&pi,0,sizeof(pi));
    if(!CreateProcessW(ps,cmd,0,0,FALSE,CREATE_NO_WINDOW,0,g_appDir,&si,&pi))return FALSE;
    if(pi.hThread)CloseHandle(pi.hThread);
    g_editorDependencyProcess=pi.hProcess;
    g_editorNeedsBuild=sourcePresent;
    g_editorLoadState=EDITOR_LOAD_DEPENDENCIES;
    g_editorLoadProgress=3;g_editorLoadTicks=0;
    wcpy(g_editorLoadStatus,L"Checking Python 3 and .NET 8 requirements...",256);
    editorLoadInvalidate();return TRUE;
}
static void prependEditorToolPath(const WCHAR* exe,BOOL setDotnetRoot){
    if(!exe||!exe[0])return;
    WCHAR directory[MAX_PATHX];wcpy(directory,exe,MAX_PATHX);
    WCHAR* slash=wlast(directory,'\\');if(!slash)return;*slash=0;
    WCHAR oldPath[16000];oldPath[0]=0;
    GetEnvironmentVariableW(L"PATH",oldPath,16000);
    WCHAR combined[18000];wcpy(combined,directory,18000);
    wcat(combined,L";",18000);wcat(combined,oldPath,18000);
    SetEnvironmentVariableW(L"PATH",combined);
    if(setDotnetRoot)SetEnvironmentVariableW(L"DOTNET_ROOT",directory);
}
static void showEditorDependencySummary(){
    WCHAR py[256],pyst[128],net[256],netst[128],desktop[128],git[256],gitst[128],message[1250];
    GetPrivateProfileStringW(L"Dependencies",L"PythonVersion",L"?",py,256,g_editorDependencyResult);
    GetPrivateProfileStringW(L"Dependencies",L"PythonState",L"?",pyst,128,g_editorDependencyResult);
    GetPrivateProfileStringW(L"Dependencies",L"DotnetVersion",L"?",net,256,g_editorDependencyResult);
    GetPrivateProfileStringW(L"Dependencies",L"DotnetState",L"?",netst,128,g_editorDependencyResult);
    GetPrivateProfileStringW(L"Dependencies",L"DesktopState",L"?",desktop,128,g_editorDependencyResult);
    GetPrivateProfileStringW(L"Dependencies",L"GitVersion",L"?",git,256,g_editorDependencyResult);
    GetPrivateProfileStringW(L"Dependencies",L"GitState",L"?",gitst,128,g_editorDependencyResult);
    wcpy(message,L"Dependency verification completed.\r\n\r\nPython: ",1250);wcat(message,py,1250);
    wcat(message,L" (",1250);wcat(message,pyst,1250);wcat(message,L")\r\n.NET 8 SDK: ",1250);
    wcat(message,net,1250);wcat(message,L" (",1250);wcat(message,netst,1250);
    wcat(message,L")\r\n.NET 8 Windows Desktop runtime: ",1250);wcat(message,desktop,1250);
    wcat(message,L"\r\nGit: ",1250);wcat(message,git,1250);wcat(message,L" (",1250);wcat(message,gitst,1250);wcat(message,L")",1250);
    wcat(message,g_editorNeedsBuild?L"\r\n\r\nEditor source detected: full rebuild will begin now.":L"\r\n\r\nEditor is already compiled: starting normally.",1250);
    MessageBoxW(g_main,message,L"REX Studio - Dependencies",MB_OK|MB_ICONINFORMATION);
}
static BOOL startFirstEditorBuild(){
    WCHAR bat[MAX_PATHX];joinPath(bat,MAX_PATHX,g_appDir,L"Editor\\BuildEditorImGui.bat");
    if(!pathExists(bat))return FALSE;
    WCHAR cmd[MAX_PATHX*2];wcpy(cmd,L"cmd.exe /D /C \"\"",MAX_PATHX*2);wcat(cmd,bat,MAX_PATHX*2);wcat(cmd,L"\"\"",MAX_PATHX*2);
    STARTUPINFOW si;memset(&si,0,sizeof(si));si.cb=sizeof(si);PROCESS_INFORMATION pi;memset(&pi,0,sizeof(pi));
    if(!CreateProcessW(0,cmd,0,0,FALSE,CREATE_NO_WINDOW,0,g_appDir,&si,&pi))return FALSE;
    if(pi.hThread)CloseHandle(pi.hThread);g_editorBuildProcess=pi.hProcess;
    g_editorLoadState=EDITOR_LOAD_BUILDING;g_editorLoadProgress=8;wcpy(g_editorLoadStatus,L"Rebuilding editor sources...",256);editorLoadInvalidate();
    return TRUE;
}
static void finishEditorLoading(){
    KillTimer(g_main,91);if(g_editorBuildProcess){CloseHandle(g_editorBuildProcess);g_editorBuildProcess=0;}if(g_editorDependencyProcess){CloseHandle(g_editorDependencyProcess);g_editorDependencyProcess=0;}if(g_editorProcess){CloseHandle(g_editorProcess);g_editorProcess=0;}g_editorPid=0;g_editorLoadProgress=100;wcpy(g_editorLoadStatus,L"Editor ready",256);editorLoadInvalidate();g_editorLoadState=EDITOR_LOAD_IDLE;InvalidateRect(g_main,0,FALSE);
}
static void failEditorLoading(const WCHAR* message){
    KillTimer(g_main,91);if(g_editorBuildProcess){CloseHandle(g_editorBuildProcess);g_editorBuildProcess=0;}if(g_editorDependencyProcess){CloseHandle(g_editorDependencyProcess);g_editorDependencyProcess=0;}if(g_editorProcess){CloseHandle(g_editorProcess);g_editorProcess=0;}g_editorPid=0;g_editorLoadState=EDITOR_LOAD_IDLE;InvalidateRect(g_main,0,FALSE);MessageBoxW(g_main,message,L"Rain Editor Xtreme",MB_OK|MB_ICONERROR);
}
static void pollEditorLoading(){
    if(g_editorLoadState==EDITOR_LOAD_DEPENDENCIES){
        DWORD ec=STILL_ACTIVE;
        if(!g_editorDependencyProcess||!GetExitCodeProcess(g_editorDependencyProcess,&ec)){
            failEditorLoading(L"Could not read the Python/.NET dependency setup process state.");return;
        }
        if(ec==STILL_ACTIVE){
            WCHAR stage[256];GetPrivateProfileStringW(L"Dependencies",L"Status",L"Checking dependencies...",stage,256,g_editorDependencyResult);
            wcpy(g_editorLoadStatus,stage,256);
            g_editorLoadTicks++;if(g_editorLoadTicks%12==0&&g_editorLoadProgress<64)g_editorLoadProgress++;
            editorLoadInvalidate();return;
        }
        CloseHandle(g_editorDependencyProcess);g_editorDependencyProcess=0;
        WCHAR outcome[80];GetPrivateProfileStringW(L"Dependencies",L"Outcome",L"",outcome,80,g_editorDependencyResult);
        if(ec!=0||wcmpci(outcome,L"OK")!=0){
            WCHAR details[640],message[1000];
            GetPrivateProfileStringW(L"Dependencies",L"Details",L"Setup did not complete successfully",details,640,g_editorDependencyResult);
            wcpy(message,L"Python/.NET setup failed: ",1000);wcat(message,details,1000);
            wcat(message,L"\r\n\r\nCheck %LOCALAPPDATA%\\REX\\Logs\\dependencies_setup.log. No build or old editor was launched.",1000);
            failEditorLoading(message);return;
        }
        WCHAR python[MAX_PATHX],dotnet[MAX_PATHX];
        GetPrivateProfileStringW(L"Dependencies",L"PythonExe",L"",python,MAX_PATHX,g_editorDependencyResult);
        GetPrivateProfileStringW(L"Dependencies",L"DotnetExe",L"",dotnet,MAX_PATHX,g_editorDependencyResult);
        if(!pathExists(python)||!pathExists(dotnet)){
            failEditorLoading(L"Dependency setup returned missing executable paths; refusing to launch the editor.");return;
        }
        prependEditorToolPath(python,FALSE);
        prependEditorToolPath(dotnet,TRUE);
        KillTimer(g_main,91); // stop poll re-entry during modal summary: timer fired with dependency handle=0 and raised a false error
        showEditorDependencySummary();
        SetTimer(g_main,91,120,0);
        if(g_editorNeedsBuild){
            if(!startFirstEditorBuild())failEditorLoading(L"Dependencies are ready, but Editor\\BuildEditorImGui.bat could not start.");
        }else{
            g_editorLoadState=EDITOR_LOAD_STARTING;g_editorLoadProgress=72;
            wcpy(g_editorLoadStatus,L"Starting editor...",256);editorLoadInvalidate();
            if(!startEditorExecutable())failEditorLoading(L"Dependencies are ready, but editor executable could not start.");
        }
        return;
    }
    if(g_editorLoadState==EDITOR_LOAD_BUILDING){
        if(g_editorLoadProgress<68)g_editorLoadProgress+=1;DWORD ec=STILL_ACTIVE;if(!g_editorBuildProcess||!GetExitCodeProcess(g_editorBuildProcess,&ec)){failEditorLoading(L"Could not read the editor build process state.");return;}if(ec==STILL_ACTIVE){editorLoadInvalidate();return;}
        CloseHandle(g_editorBuildProcess);g_editorBuildProcess=0;if(ec!=0){failEditorLoading(L"The editor failed to build. Check %LOCALAPPDATA%\\REX\\Logs\\editor_imgui_build.log. Source was preserved.");return;}
        g_editorLoadState=EDITOR_LOAD_STARTING;g_editorLoadProgress=74;wcpy(g_editorLoadStatus,L"Starting editor...",256);editorLoadInvalidate();if(!startEditorExecutable())failEditorLoading(L"The editor was built but could not be started.");return;
    }
    if(g_editorLoadState==EDITOR_LOAD_WAIT_WINDOW){
        if(g_editorLoadProgress<97)g_editorLoadProgress+=1;g_editorWindowSeen=FALSE;if(g_editorPid)EnumWindows(enumEditorWindowProc,(LPARAM)g_editorPid);if(g_editorWindowSeen){finishEditorLoading();return;}
        DWORD ec=STILL_ACTIVE;if(!g_editorProcess||!GetExitCodeProcess(g_editorProcess,&ec)){failEditorLoading(L"Could not read the editor process state.");return;}if(ec!=STILL_ACTIVE){failEditorLoading(L"The editor exited before its window appeared. Check %LOCALAPPDATA%\\REX\\Logs\\editor_imgui_runtime.log.");return;}editorLoadInvalidate();return;
    }
}
static void launchMainEditor(){
    if(g_editorLoadState!=EDITOR_LOAD_IDLE)return;
    WCHAR exe[MAX_PATHX];BOOL hasExecutable=findEditorRuntime(g_appDir,exe,MAX_PATHX);
    BOOL hasSource=hasEditorSource(g_appDir);
    if(!hasSource && (!hasExecutable||!isRealEditorExecutable(exe))){
        MessageBoxW(g_main,L"Editor C# source and executable are missing, or this install contains an obsolete bootstrap executable. Please reinstall the complete package.",L"Rain Editor Xtreme",MB_OK|MB_ICONERROR);
        return;
    }
    if(hasSource){WCHAR bat[MAX_PATHX];joinPath(bat,MAX_PATHX,g_appDir,L"Editor\\BuildEditorImGui.bat");
        if(!pathExists(bat)){MessageBoxW(g_main,L"Editor source exists but the internal build script Editor\\BuildEditorImGui.bat is missing. No old executable was opened.",L"Rain Editor Xtreme",MB_OK|MB_ICONERROR);return;}}
    if(!beginEditorDependencyCheck(hasSource)){
        MessageBoxW(g_main,L"Could not start the integrated Python/.NET checker. Make sure Rex\\Tools\\CheckAndInstallDependencies.ps1 is present and PowerShell is available. No editor was launched.",L"Rain Editor Xtreme",MB_OK|MB_ICONERROR);
        return;
    }
    SetTimer(g_main,91,120,0);InvalidateRect(g_main,0,FALSE);
}

static void setPageVisible(){BOOL preview=g_page==1;if(g_previewCanvas)ShowWindow(g_previewCanvas,preview?SW_SHOW:0);if(g_main)InvalidateRect(g_main,0,FALSE);}

struct UiBox{int l,t,r,b;};
static BOOL ptIn(const UiBox& q,int x,int y){return x>=q.l&&x<q.r&&y>=q.t&&y<q.b;}
static UiBox navBox(int i){return UiBox{18,112+i*48,184,152+i*48};}
static void uiMetrics(HWND h,int& W,int& H,int& side,int& x,int& cw){RECT r;GetClientRect(h,&r);W=r.right;H=r.bottom;side=210;x=side+28;cw=maxi(520,W-x-28);}
static UiBox dropBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);return UiBox{x,126,x+cw,232};}
static UiBox queueBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);return UiBox{x,270,x+cw,H-202};}
static UiBox removeBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);return UiBox{x+18,H-144,x+168,H-108};}
static UiBox startBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);return UiBox{x+cw-222,H-166,x+cw-18,H-112};}
static UiBox searchBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);return UiBox{x,126,x+cw-178,164};}
static UiBox toggleBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);return UiBox{x+cw-160,126,x+cw,164};}
static int previewListWidth(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);return maxi(310,mini(390,cw*31/100));}
static UiBox previewListBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);int lw=previewListWidth(h);return UiBox{x,190,x+lw,H-24};}
static UiBox prefBrowseBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);return UiBox{x+cw-286,214,x+cw-154,252};}
static UiBox prefLocalBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);return UiBox{x+cw-144,214,x+cw-18,252};}
static UiBox prefThreadsMinusBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);return UiBox{x+18,374,x+62,412};}
static UiBox prefThreadsPlusBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);return UiBox{x+156,374,x+200,412};}
static UiBox editorMainBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);return UiBox{x+18,188,x+cw-18,258};} // full-width while Voxel Room Editor button hidden
static UiBox editorVoxelBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);int gap=18,bw=(cw-gap)/2;return UiBox{x+bw+9,188,x+cw-18,258};}
static UiBox updaterModalBox(HWND h){RECT r;GetClientRect(h,&r);int w=620,hh=270;if(g_updaterState==UPDATER_NEED_REPO)hh=300;if(g_updaterState==UPDATER_DOWNLOADING)hh=230;return UiBox{(r.right-w)/2,(r.bottom-hh)/2,(r.right+w)/2,(r.bottom+hh)/2};}
static UiBox updaterPrimaryBox(HWND h){UiBox b=updaterModalBox(h);return UiBox{b.r-236,b.b-62,b.r-126,b.b-24};}
static UiBox updaterSecondaryBox(HWND h){UiBox b=updaterModalBox(h);return UiBox{b.r-116,b.b-62,b.r-24,b.b-24};}
static UiBox updaterRepoFieldBox(HWND h){UiBox b=updaterModalBox(h);return UiBox{b.l+28,b.t+116,b.r-28,b.t+158};}
static UiBox welcomeBox(HWND h){RECT r;GetClientRect(h,&r);int w=680,hh=390;return UiBox{(r.right-w)/2,(r.bottom-hh)/2,(r.right+w)/2,(r.bottom+hh)/2};}
static UiBox welcomeGotItBox(HWND h){UiBox b=welcomeBox(h);return UiBox{b.r-126,b.b-58,b.r-24,b.b-22};}
static UiBox voxelWorldWipBox(HWND h){RECT r;GetClientRect(h,&r);int w=480,hh=184;return UiBox{(r.right-w)/2,(r.bottom-hh)/2,(r.right+w)/2,(r.bottom+hh)/2};}
static UiBox voxelWorldWipOkBox(HWND h){UiBox b=voxelWorldWipBox(h);return UiBox{b.r-116,b.b-58,b.r-24,b.b-22};}

enum{UI_NONE=0,UI_NAV_RENDER=1,UI_NAV_PREVIEWS=2,UI_NAV_PREFS=3,UI_NAV_EDITOR=4,UI_ADD=10,UI_REMOVE=11,UI_START=12,UI_SEARCH=20,UI_TOGGLE=21,UI_PREF_BROWSE=30,UI_PREF_LOCAL=31,UI_PREF_THREADS_MINUS=32,UI_PREF_THREADS_PLUS=33,UI_EDITOR_MAIN=40,UI_EDITOR_VOXELS=41,UI_UPDATER_PRIMARY=50,UI_UPDATER_SECONDARY=51,UI_UPDATER_REPO_FIELD=52,UI_WELCOME_GOTIT=60,UI_VOXEL_WIP_OK=61,UI_JOB_BASE=1000,UI_PREVIEW_BASE=2000};
static int uiHit(HWND h,int mx,int my){
    if(g_editorLoadState!=EDITOR_LOAD_IDLE)return UI_NONE;
    if(g_voxelWorldWipPopup){if(ptIn(voxelWorldWipOkBox(h),mx,my))return UI_VOXEL_WIP_OK;return UI_NONE;}
    if(g_updaterState==UPDATER_NEED_REPO){if(ptIn(updaterRepoFieldBox(h),mx,my))return UI_UPDATER_REPO_FIELD;if(ptIn(updaterPrimaryBox(h),mx,my))return UI_UPDATER_PRIMARY;if(ptIn(updaterSecondaryBox(h),mx,my))return UI_UPDATER_SECONDARY;return UI_NONE;}
    if(g_updaterState==UPDATER_AVAILABLE||g_updaterState==UPDATER_ERROR){if(ptIn(updaterPrimaryBox(h),mx,my))return UI_UPDATER_PRIMARY;if(ptIn(updaterSecondaryBox(h),mx,my))return UI_UPDATER_SECONDARY;return UI_NONE;}
    if(g_updaterState==UPDATER_DOWNLOADING)return UI_NONE;
    if(!g_welcomeShown){if(ptIn(welcomeGotItBox(h),mx,my))return UI_WELCOME_GOTIT;return UI_NONE;}
    if(ptIn(navBox(0),mx,my))return UI_NAV_EDITOR;if(g_page==0){if(ptIn(dropBox(h),mx,my))return UI_ADD;if(ptIn(removeBox(h),mx,my))return UI_REMOVE;if(ptIn(startBox(h),mx,my))return UI_START;UiBox q=queueBox(h);if(ptIn(q,mx,my)){int row=(my-(q.t+68))/34+g_queueScroll;if(my>=q.t+68&&row>=0&&row<g_jobCount)return UI_JOB_BASE+row;}}else if(g_page==1){if(ptIn(searchBox(h),mx,my))return UI_SEARCH;if(ptIn(toggleBox(h),mx,my))return UI_TOGGLE;UiBox q=previewListBox(h);if(ptIn(q,mx,my)){int row=(my-(q.t+42))/34+g_previewScroll;if(my>=q.t+42&&row>=0&&row<g_filteredCount)return UI_PREVIEW_BASE+row;}}else if(g_page==2){if(ptIn(prefBrowseBox(h),mx,my))return UI_PREF_BROWSE;if(ptIn(prefLocalBox(h),mx,my))return UI_PREF_LOCAL;if(ptIn(prefThreadsMinusBox(h),mx,my))return UI_PREF_THREADS_MINUS;if(ptIn(prefThreadsPlusBox(h),mx,my))return UI_PREF_THREADS_PLUS;}else if(g_page==3){if(ptIn(editorMainBox(h),mx,my))return UI_EDITOR_MAIN;}return UI_NONE;}


static UiBox previewViewportBox(HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);int lw=previewListWidth(h);return UiBox{x+lw+18,190,x+cw,H-24};}
static void layout(HWND h){if(!g_previewCanvas)return;if(g_page==1){UiBox p=previewViewportBox(h);int top=p.t+38;MoveWindow(g_previewCanvas,p.l+8,top,p.r-p.l-16,p.b-top-8,TRUE);ShowWindow(g_previewCanvas,SW_SHOW);}else ShowWindow(g_previewCanvas,0);}
static void fillBox(HDC dc,const UiBox& b,COLORREF color){RECT r={b.l,b.t,b.r,b.b};HBRUSH br=CreateSolidBrush(color);FillRect(dc,&r,br);DeleteObject(br);}
static void panelBox(HDC dc,const UiBox& b,COLORREF color,int radius=0){
    // Purple Comfy: windows/popups 10 px; children/frames 5 px.
    int rr=radius<=0?10:radius;HBRUSH br=CreateSolidBrush(color);HBRUSH oldBr=(HBRUSH)SelectObject(dc,br);HPEN pen=CreatePen(PS_SOLID,1,C_BORDER);HPEN oldPen=(HPEN)SelectObject(dc,pen);RoundRect(dc,b.l,b.t,b.r,b.b,rr*2,rr*2);SelectObject(dc,oldPen);SelectObject(dc,oldBr);DeleteObject(pen);DeleteObject(br);
}
static void uiText(HDC dc,const UiBox& b,const WCHAR* text,HFONT font,COLORREF color,UINT flags=DT_LEFT|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX){SetBkMode(dc,TRANSPARENT);SetTextColor(dc,color);SelectObject(dc,font);RECT r={b.l,b.t,b.r,b.b};DrawTextW(dc,text,-1,&r,flags);}
static void uiButtonPaint(HDC dc,const UiBox& b,int id,const WCHAR* text,BOOL primary=FALSE,BOOL selected=FALSE,BOOL disabled=FALSE){BOOL hover=g_uiHover==id,down=g_uiPressed==id;COLORREF bg=selected?C_SELECTED:(primary?C_ACCENT:C_PANEL2);if(disabled)bg=C_PANEL2;else if(down)bg=C_ACTIVE;else if(hover)bg=C_HOVER;panelBox(dc,b,bg,5);uiText(dc,UiBox{b.l+10,b.t,b.r-10,b.b},text,g_font11,disabled?C_MUTED:C_TEXT,DT_CENTER|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);}
static int clampi(int v,int lo,int hi){return v<lo?lo:(v>hi?hi:v);}
static void progressPaint(HDC dc,const UiBox& b,int pct){panelBox(dc,b,C_PANEL2,5);int p=clampi(pct,0,100);UiBox f=b;f.r=f.l+((b.r-b.l)*p)/100;if(f.r>f.l+2){HBRUSH br=CreateSolidBrush(C_ACCENT);RECT rr={f.l+1,f.t+1,f.r-1,f.b-1};FillRect(dc,&rr,br);DeleteObject(br);}}
static void lineH(HDC dc,int x1,int x2,int y,COLORREF c){HPEN p=CreatePen(PS_SOLID,1,c);HPEN o=(HPEN)SelectObject(dc,p);MoveToEx(dc,x1,y,0);LineTo(dc,x2,y);SelectObject(dc,o);DeleteObject(p);}
static void paintSidebar(HDC dc,int H){fillBox(dc,UiBox{0,0,210,H},C_PANEL);HPEN p=CreatePen(PS_SOLID,1,C_BORDER);HPEN o=(HPEN)SelectObject(dc,p);MoveToEx(dc,209,0,0);LineTo(dc,209,H);SelectObject(dc,o);DeleteObject(p);uiText(dc,UiBox{20,18,192,47},L"Rain Editor Xtreme",g_font13,C_TEXT);uiText(dc,UiBox{20,48,192,72},L"REX Studio  •  v1.0",g_font10,C_MUTED);uiText(dc,UiBox{20,82,192,104},L"WORKSPACE",g_font10,C_MUTED);uiButtonPaint(dc,navBox(0),UI_NAV_EDITOR,L"Editor",FALSE,g_page==3,FALSE);uiText(dc,UiBox{20,H-46,192,H-18},L"Simple tools. Vanilla-compatible output.",g_font10,C_MUTED,DT_LEFT|DT_VCENTER|DT_SINGLELINE|DT_END_ELLIPSIS|DT_NOPREFIX);}
static void paintHeader(HDC dc,int x,int cw){const WCHAR* title=g_page==0?L"Render Queue":g_page==1?L"Rendered Rooms":g_page==2?L"Preferences":L"Editor Tools";const WCHAR* sub=g_page==0?L"Queue room TXT files and render them with the official pipeline.":g_page==1?L"Browse rendered rooms and inspect the runtime preview.":g_page==2?L"Configure where voxel room output is written.":L"Open the REX editor.";uiText(dc,UiBox{x,18,x+cw,54},title,g_font18,C_TEXT);uiText(dc,UiBox{x,56,x+cw,82},sub,g_font10,C_MUTED,DT_LEFT|DT_VCENTER|DT_SINGLELINE|DT_END_ELLIPSIS|DT_NOPREFIX);fillBox(dc,UiBox{x,94,x+48,97},C_ACCENT);}
static void paintDrop(HDC dc,HWND h){UiBox b=dropBox(h);panelBox(dc,b,g_uiHover==UI_ADD?C_PANEL2:C_CARD,5);uiText(dc,UiBox{b.l+20,b.t+14,b.r-20,b.t+44},L"Add room TXT files",g_font13,C_TEXT,DT_CENTER|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);uiText(dc,UiBox{b.l+20,b.t+44,b.r-20,b.t+72},L"Voxel World renderer is currently WIP",g_font10,C_MUTED,DT_CENTER|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);uiText(dc,UiBox{b.l+20,b.t+72,b.r-20,b.b-8},L"Click for details",g_font10,C_ACCENT2,DT_CENTER|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);}
static void paintQueue(HDC dc,HWND h){UiBox q=queueBox(h);panelBox(dc,q,C_CARD,5);uiText(dc,UiBox{q.l+14,q.t+6,q.r-14,q.t+34},L"RENDER QUEUE",g_font10,C_MUTED);int innerL=q.l+12,innerR=q.r-12,top=q.t+38,w=innerR-innerL;int c0=w*14/100,c1=w*7/100,c2=w*29/100,c3=w*28/100,c4=w*12/100;int xs[7]={innerL,innerL+c0,innerL+c0+c1,innerL+c0+c1+c2,innerL+c0+c1+c2+c3,innerL+c0+c1+c2+c3+c4,innerR};fillBox(dc,UiBox{innerL,top,innerR,top+30},C_PANEL2);const WCHAR* hd[6]={L"Room",L"Region",L"Source TXT",L"Output",L"Status",L"Time"};for(int c=0;c<6;c++)uiText(dc,UiBox{xs[c]+8,top,xs[c+1]-6,top+30},hd[c],g_font10,C_MUTED);int maxRows=maxi(1,(q.b-(top+30)-8)/34);int maxScroll=maxi(0,g_jobCount-maxRows);g_queueScroll=mini(g_queueScroll,maxScroll);for(int vr=0;vr<maxRows;vr++){int i=g_queueScroll+vr;if(i>=g_jobCount)break;int y=top+30+vr*34;BOOL sel=i==g_selectedJob,hov=g_uiHover==UI_JOB_BASE+i;if(sel||hov)fillBox(dc,UiBox{innerL,y,innerR,y+33},sel?C_SELECTED:C_PANEL2);WCHAR et[32];formatElapsed(&g_jobs[i],et,32);const WCHAR* cells[6]={g_jobs[i].stem,g_jobs[i].region,g_jobs[i].path,g_jobs[i].output,g_jobs[i].status[0]?g_jobs[i].status:L"Queued",et};for(int c=0;c<6;c++)uiText(dc,UiBox{xs[c]+8,y,xs[c+1]-6,y+33},cells[c],g_font10,C_TEXT,DT_LEFT|DT_VCENTER|DT_SINGLELINE|DT_END_ELLIPSIS|DT_NOPREFIX);lineH(dc,innerL,innerR,y+33,C_BORDER);}if(g_jobCount==0)uiText(dc,UiBox{innerL+20,top+70,innerR-20,top+116},L"No rooms queued yet. Drop a TXT above to get started.",g_font11,C_MUTED,DT_CENTER|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);}
static void paintRenderFooter(HDC dc,HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);UiBox b={x,H-188,x+cw,H-24};panelBox(dc,b,C_CARD,5);WCHAR count[64],n[24];wcpy(count,L"Rooms queued: ",64);intToW(g_jobCount,n,24);wcat(count,n,64);uiText(dc,UiBox{b.l+18,b.t+12,b.l+172,b.t+36},count,g_font10,C_MUTED);uiButtonPaint(dc,removeBox(h),UI_REMOVE,L"Remove selected",FALSE,FALSE,g_rendering||g_selectedJob<0);uiButtonPaint(dc,startBox(h),UI_START,g_rendering?L"Rendering…":L"Start rendering",TRUE,FALSE,g_rendering||g_jobCount<=0);int pl=b.l+188,pr=b.r-246;WCHAR step[600];wcpy(step,L"Current step: ",600);wcat(step,g_status,600);if(g_stepDetail[0]){wcat(step,L"  •  ",600);wcat(step,g_stepDetail,600);}uiText(dc,UiBox{pl,b.t+10,pr,b.t+32},step,g_font10,C_TEXT,DT_LEFT|DT_VCENTER|DT_SINGLELINE|DT_END_ELLIPSIS|DT_NOPREFIX);progressPaint(dc,UiBox{pl,b.t+37,pr,b.t+49},g_stepProgress);uiText(dc,UiBox{pl,b.t+55,pr,b.t+75},L"Current room",g_font10,C_MUTED);progressPaint(dc,UiBox{pl,b.t+78,pr,b.t+90},g_roomProgress);uiText(dc,UiBox{pl,b.t+96,pr,b.t+116},L"Overall queue",g_font10,C_MUTED);progressPaint(dc,UiBox{pl,b.t+119,pr,b.t+131},g_overallProgress);}
static void paintPreviewPage(HDC dc,HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);UiBox sb=searchBox(h);panelBox(dc,sb,g_searchActive?C_PANEL2:C_CARD,5);WCHAR shown[300];wcpy(shown,g_previewFilter[0]?g_previewFilter:L"Search rendered rooms",300);if(g_searchActive){int n=wlen(shown);if(n<298){shown[n]='|';shown[n+1]=0;}}uiText(dc,UiBox{sb.l+12,sb.t,sb.r-12,sb.b},shown,g_font10,g_previewFilter[0]?C_TEXT:C_MUTED);uiButtonPaint(dc,toggleBox(h),UI_TOGGLE,g_preRender?L"Pre-render  ON":L"Pre-render  OFF",FALSE,g_preRender,FALSE);UiBox q=previewListBox(h);panelBox(dc,q,C_CARD,5);uiText(dc,UiBox{q.l+14,q.t+7,q.r-14,q.t+34},L"ROOMS",g_font10,C_MUTED);int top=q.t+42,maxRows=maxi(1,(q.b-top-8)/34),maxScroll=maxi(0,g_filteredCount-maxRows);g_previewScroll=mini(g_previewScroll,maxScroll);for(int vr=0;vr<maxRows;vr++){int fi=g_previewScroll+vr;if(fi>=g_filteredCount)break;int idx=g_filteredMap[fi],y=top+vr*34;BOOL sel=fi==g_selectedPreview,hov=g_uiHover==UI_PREVIEW_BASE+fi;if(sel||hov)fillBox(dc,UiBox{q.l+8,y,q.r-8,y+33},sel?C_SELECTED:C_PANEL2);uiText(dc,UiBox{q.l+16,y,q.l+90,y+33},g_previews[idx].region,g_font10,C_MUTED);uiText(dc,UiBox{q.l+94,y,q.r-16,y+33},g_previews[idx].room,g_font10,C_TEXT,DT_LEFT|DT_VCENTER|DT_SINGLELINE|DT_END_ELLIPSIS|DT_NOPREFIX);}if(!g_filteredCount)uiText(dc,UiBox{q.l+20,top+30,q.r-20,top+76},L"No rendered rooms found.",g_font11,C_MUTED,DT_CENTER|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);UiBox pv=previewViewportBox(h);panelBox(dc,pv,C_CARD,5);uiText(dc,UiBox{pv.l+14,pv.t+6,pv.r-14,pv.t+34},L"PREVIEW",g_font10,C_MUTED);if(g_selectedPreview<0)uiText(dc,UiBox{pv.l+24,pv.t+70,pv.r-24,pv.t+116},L"Select a rendered room from the list.",g_font11,C_MUTED,DT_CENTER|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);}
static void paintPrefsPage(HDC dc,HWND h){
    int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);
    UiBox card={x,140,x+cw,292};panelBox(dc,card,C_CARD,5);
    uiText(dc,UiBox{card.l+18,card.t+14,card.r-18,card.t+44},L"Voxel output folder",g_font13,C_TEXT);
    uiText(dc,UiBox{card.l+18,card.t+42,card.r-18,card.t+68},L"Finished .vwroom.gz files are organized by region here.",g_font10,C_MUTED);
    UiBox path={card.l+18,214,card.r-304,252};panelBox(dc,path,C_PANEL2,5);
    uiText(dc,UiBox{path.l+10,path.t,path.r-10,path.b},g_voxelsFolder[0]?g_voxelsFolder:L"Local Studio output (rendered\\REGION)",g_font10,g_voxelsFolder[0]?C_TEXT:C_MUTED,DT_LEFT|DT_VCENTER|DT_SINGLELINE|DT_END_ELLIPSIS|DT_NOPREFIX);
    uiButtonPaint(dc,prefBrowseBox(h),UI_PREF_BROWSE,L"Browse");uiButtonPaint(dc,prefLocalBox(h),UI_PREF_LOCAL,L"Use local");
    uiText(dc,UiBox{x+18,270,x+cw-18,318},L"Use local keeps output inside this Studio folder. Choose the game's Voxels folder when you want renders available immediately.",g_font10,C_MUTED,DT_LEFT|DT_WORDBREAK|DT_NOPREFIX);
    UiBox threads={x,324,x+cw,474};panelBox(dc,threads,C_CARD,5);
    uiText(dc,UiBox{threads.l+18,threads.t+12,threads.r-18,threads.t+40},L"Simultaneous room render threads:",g_font13,C_TEXT);
    uiButtonPaint(dc,prefThreadsMinusBox(h),UI_PREF_THREADS_MINUS,L"-");
    WCHAR v[32],maxv[32],shown[96];intToW(g_simultaneousRoomRenderThreads,v,32);intToW(g_maxRoomRenderThreads,maxv,32);wcpy(shown,v,96);wcat(shown,L" / ",96);wcat(shown,maxv,96);
    panelBox(dc,UiBox{x+72,374,x+146,412},C_PANEL2,5);uiText(dc,UiBox{x+72,374,x+146,412},shown,g_font11,C_TEXT,DT_CENTER|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);
    uiButtonPaint(dc,prefThreadsPlusBox(h),UI_PREF_THREADS_PLUS,L"+");
    uiText(dc,UiBox{x+18,422,x+cw-18,460},L"The more threads you allocate, the more CPU usage there will be when rendering many rooms at once.",g_font10,C_MUTED,DT_LEFT|DT_WORDBREAK|DT_NOPREFIX);
}
static void paintEditorPage(HDC dc,HWND h){int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);UiBox card={x,140,x+cw,306};panelBox(dc,card,C_CARD,5);uiText(dc,UiBox{card.l+18,card.t+14,card.r-18,card.t+44},L"Launch tools",g_font13,C_TEXT);uiText(dc,UiBox{card.l+18,card.t+43,card.r-18,card.t+70},L"Open the REX room/world editor.",g_font10,C_MUTED);uiButtonPaint(dc,editorMainBox(h),UI_EDITOR_MAIN,L"REX Editor",TRUE);uiText(dc,UiBox{card.l+18,card.t+136,card.r-18,card.t+160},L"Python / .NET 8 check + auto-install before editor launch.",g_font10,C_MUTED);}
static void browseVoxels();
static void paintWelcomeOverlay(HDC dc,HWND h){
    if(g_welcomeShown||g_updaterState!=UPDATER_IDLE)return;UiBox b=welcomeBox(h);panelBox(dc,b,C_CARD,0);
    uiText(dc,UiBox{b.l+28,b.t+22,b.r-28,b.t+58},L"Welcome to REX Studio",g_font18,C_TEXT);
    uiText(dc,UiBox{b.l+28,b.t+72,b.r-28,b.t+98},L"Quick overview",g_font13,C_ACCENT2);
    uiText(dc,UiBox{b.l+28,b.t+106,b.r-28,b.t+150},L"Render",g_font13,C_TEXT);uiText(dc,UiBox{b.l+160,b.t+118,b.r-28,b.t+158},L"It's where you render editor Room (room .txt) to convert to a voxel room, using the Voxel World mod (WIP).",g_font10,C_MUTED,DT_LEFT|DT_WORDBREAK|DT_NOPREFIX);
    uiText(dc,UiBox{b.l+28,b.t+164,b.r-28,b.t+206},L"Launch editors",g_font13,C_TEXT);uiText(dc,UiBox{b.l+160,b.t+176,b.r-28,b.t+208},L"It's the REX editor and the Voxel Room Editor (WIP).",g_font10,C_MUTED,DT_LEFT|DT_WORDBREAK|DT_NOPREFIX);
    uiText(dc,UiBox{b.l+28,b.t+220,b.r-28,b.t+256},L"Previews",g_font13,C_TEXT);uiText(dc,UiBox{b.l+160,b.t+232,b.r-28,b.t+268},L"You can see a simple preview of how the voxel version of a room is.",g_font10,C_MUTED,DT_LEFT|DT_WORDBREAK|DT_NOPREFIX);
    uiText(dc,UiBox{b.l+28,b.t+274,b.r-28,b.t+308},L"Preferences",g_font13,C_TEXT);uiText(dc,UiBox{b.l+160,b.t+286,b.r-28,b.t+314},L"It's just settings.",g_font10,C_MUTED,DT_LEFT|DT_WORDBREAK|DT_NOPREFIX);
    uiButtonPaint(dc,welcomeGotItBox(h),UI_WELCOME_GOTIT,L"Got it",TRUE);
}
static void shortRelease(const WCHAR* src,WCHAR* out,int cap){int i=0;for(;src&&src[i]&&i<28&&i<cap-1;i++)out[i]=src[i];out[i]=0;}
static void paintUpdaterOverlay(HDC dc,HWND h){
    if(g_updaterState==UPDATER_IDLE||g_updaterState==UPDATER_CHECKING)return;UiBox b=updaterModalBox(h);panelBox(dc,b,C_CARD,0);
    if(g_updaterState==UPDATER_NEED_REPO){
        uiText(dc,UiBox{b.l+28,b.t+22,b.r-28,b.t+56},L"GitHub updater",g_font18,C_TEXT);uiText(dc,UiBox{b.l+28,b.t+64,b.r-28,b.t+108},L"Paste the GitHub repository link REX should use for Release updates. Only published Releases can update the app.",g_font10,C_MUTED,DT_LEFT|DT_WORDBREAK|DT_NOPREFIX);
        UiBox f=updaterRepoFieldBox(h);panelBox(dc,f,C_PANEL2,5);WCHAR shown[1100];wcpy(shown,g_updaterRepoEdit,1100);if(g_updaterRepoEditing&&wlen(shown)<1098)wcat(shown,L"|",1100);uiText(dc,UiBox{f.l+10,f.t,f.r-10,f.b},shown,g_font10,C_TEXT,DT_LEFT|DT_VCENTER|DT_SINGLELINE|DT_END_ELLIPSIS|DT_NOPREFIX);
        uiText(dc,UiBox{b.l+28,b.t+174,b.r-28,b.t+214},L"Private Releases use Git for Windows / GitHub Credential Manager. REX reads the credential only in memory and never stores a token.",g_font10,C_MUTED,DT_LEFT|DT_WORDBREAK|DT_NOPREFIX);
        uiButtonPaint(dc,updaterPrimaryBox(h),UI_UPDATER_PRIMARY,L"Save",TRUE);uiButtonPaint(dc,updaterSecondaryBox(h),UI_UPDATER_SECONDARY,L"Not now");return;
    }
    if(g_updaterState==UPDATER_AVAILABLE){WCHAR oldS[40],newS[40],line[128];shortRelease(g_updaterInstalledCommit,oldS,40);shortRelease(g_updaterRemoteCommit,newS,40);wcpy(line,oldS,128);wcat(line,L"  ->  ",128);wcat(line,newS,128);uiText(dc,UiBox{b.l+28,b.t+24,b.r-28,b.t+60},L"New Release found, wish to install it?",g_font18,C_TEXT);uiText(dc,UiBox{b.l+28,b.t+78,b.r-28,b.t+108},L"Only published GitHub Releases trigger updates. Source commits are ignored.",g_font10,C_MUTED);uiText(dc,UiBox{b.l+28,b.t+118,b.r-28,b.t+150},line,g_font11,C_ACCENT2,DT_CENTER|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);uiButtonPaint(dc,updaterPrimaryBox(h),UI_UPDATER_PRIMARY,L"Install Release",TRUE);uiButtonPaint(dc,updaterSecondaryBox(h),UI_UPDATER_SECONDARY,L"Later");return;}
    if(g_updaterState==UPDATER_DOWNLOADING){uiText(dc,UiBox{b.l+28,b.t+24,b.r-28,b.t+60},L"Updating Rain Editor Xtreme...",g_font18,C_TEXT);uiText(dc,UiBox{b.l+28,b.t+72,b.r-28,b.t+104},g_updaterStatus,g_font10,C_MUTED);progressPaint(dc,UiBox{b.l+28,b.t+126,b.r-28,b.t+146},g_updaterProgress);WCHAR pct[24];intToW(g_updaterProgress,pct,24);wcat(pct,L"%",24);uiText(dc,UiBox{b.l+28,b.t+154,b.r-28,b.t+180},pct,g_font10,C_MUTED,DT_RIGHT|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);return;}
    if(g_updaterState==UPDATER_ERROR){uiText(dc,UiBox{b.l+28,b.t+24,b.r-28,b.t+60},L"Updater error",g_font18,C_TEXT);uiText(dc,UiBox{b.l+28,b.t+72,b.r-28,b.b-82},g_updaterError,g_font10,C_MUTED,DT_LEFT|DT_WORDBREAK|DT_NOPREFIX);uiButtonPaint(dc,updaterPrimaryBox(h),UI_UPDATER_PRIMARY,L"Close",TRUE);return;}
}
static void paintVoxelWorldWipOverlay(HDC dc,HWND h){
    if(!g_voxelWorldWipPopup)return;
    UiBox b=voxelWorldWipBox(h);panelBox(dc,b,C_CARD,0);
    uiText(dc,UiBox{b.l+28,b.t+28,b.r-28,b.t+66},L"Voxel World mod WIP",g_font18,C_TEXT,DT_CENTER|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);
    uiText(dc,UiBox{b.l+28,b.t+76,b.r-28,b.t+112},L"StudioCore room rendering is not available yet.",g_font10,C_MUTED,DT_CENTER|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);
    uiButtonPaint(dc,voxelWorldWipOkBox(h),UI_VOXEL_WIP_OK,L"OK",TRUE);
}
static void paintEditorLoadingOverlay(HDC dc,HWND h){
    if(g_editorLoadState==EDITOR_LOAD_IDLE)return;RECT r;GetClientRect(h,&r);int w=560,hh=190;UiBox b={(r.right-w)/2,(r.bottom-hh)/2,(r.right+w)/2,(r.bottom+hh)/2};panelBox(dc,b,C_CARD,0);uiText(dc,UiBox{b.l+28,b.t+24,b.r-28,b.t+62},L"Loading editor",g_font18,C_TEXT);uiText(dc,UiBox{b.l+28,b.t+70,b.r-28,b.t+102},g_editorLoadStatus,g_font10,C_MUTED);progressPaint(dc,UiBox{b.l+28,b.t+122,b.r-28,b.t+142},g_editorLoadProgress);WCHAR pct[24];intToW(g_editorLoadProgress,pct,24);wcat(pct,L"%",24);uiText(dc,UiBox{b.l+28,b.t+150,b.r-28,b.t+176},pct,g_font10,C_MUTED,DT_RIGHT|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);
}
static void destroyMainBackbuffer(){
    if(g_mainBackDC&&g_mainBackOldBitmap)SelectObject(g_mainBackDC,g_mainBackOldBitmap);
    if(g_mainBackBitmap)DeleteObject(g_mainBackBitmap);
    if(g_mainBackDC)DeleteDC(g_mainBackDC);
    g_mainBackDC=0;g_mainBackBitmap=0;g_mainBackOldBitmap=0;g_mainBackW=0;g_mainBackH=0;
}
static BOOL ensureMainBackbuffer(HDC screen,int w,int h){
    if(w<1||h<1)return FALSE;
    if(g_mainBackDC&&g_mainBackBitmap&&g_mainBackW==w&&g_mainBackH==h)return TRUE;
    destroyMainBackbuffer();
    HDC mem=CreateCompatibleDC(screen);if(!mem)return FALSE;
    HBITMAP bmp=CreateCompatibleBitmap(screen,w,h);if(!bmp){DeleteDC(mem);return FALSE;}
    HGDIOBJ old=SelectObject(mem,bmp);
    g_mainBackDC=mem;g_mainBackBitmap=bmp;g_mainBackOldBitmap=old;g_mainBackW=w;g_mainBackH=h;return TRUE;
}
static void paintMain(HWND h){
    PAINTSTRUCT ps;HDC screen=BeginPaint(h,&ps);RECT rc;GetClientRect(h,&rc);int ww=maxi(1,rc.right-rc.left),hh=maxi(1,rc.bottom-rc.top);
    HDC dc=ensureMainBackbuffer(screen,ww,hh)?g_mainBackDC:screen;
    FillRect(dc,&rc,g_brushBg);int W,H,side,x,cw;uiMetrics(h,W,H,side,x,cw);paintSidebar(dc,H);paintHeader(dc,x,cw);if(g_page==0){paintDrop(dc,h);paintQueue(dc,h);paintRenderFooter(dc,h);}else if(g_page==1)paintPreviewPage(dc,h);else if(g_page==2)paintPrefsPage(dc,h);else paintEditorPage(dc,h);paintWelcomeOverlay(dc,h);paintUpdaterOverlay(dc,h);paintVoxelWorldWipOverlay(dc,h);paintEditorLoadingOverlay(dc,h);
    if(dc!=screen){RECT d=ps.rcPaint;if(d.left<0)d.left=0;if(d.top<0)d.top=0;if(d.right>ww)d.right=ww;if(d.bottom>hh)d.bottom=hh;if(d.right>d.left&&d.bottom>d.top)BitBlt(screen,d.left,d.top,d.right-d.left,d.bottom-d.top,dc,d.left,d.top,SRCCOPY);}
    EndPaint(h,&ps);
}
static __declspec(noinline) void activateUi(HWND h,int id){
    if(id==UI_VOXEL_WIP_OK){g_voxelWorldWipPopup=FALSE;InvalidateRect(h,0,FALSE);return;}
    if(id==UI_WELCOME_GOTIT){g_welcomeShown=TRUE;saveSettings();InvalidateRect(h,0,FALSE);return;}
    if(id==UI_UPDATER_REPO_FIELD){g_updaterRepoEditing=TRUE;SetFocus(h);InvalidateRect(h,0,FALSE);return;}
    if(id==UI_UPDATER_PRIMARY){
        if(g_updaterState==UPDATER_NEED_REPO){trimW(g_updaterRepoEdit);if(!g_updaterRepoEdit[0])return;wcpy(g_updaterRepo,g_updaterRepoEdit,1024);if(!writeSmallTextFile(g_updaterRepoFile,g_updaterRepo)){updaterSetError(L"Could not save the GitHub repository link in AppData.");return;}g_updaterRepoEditing=FALSE;startUpdaterCheck();InvalidateRect(h,0,FALSE);return;}
        if(g_updaterState==UPDATER_AVAILABLE){startUpdaterInstall();InvalidateRect(h,0,FALSE);return;}
        if(g_updaterState==UPDATER_ERROR){g_updaterState=UPDATER_IDLE;g_updaterError[0]=0;InvalidateRect(h,0,FALSE);return;}
    }
    if(id==UI_UPDATER_SECONDARY){if(g_updaterState==UPDATER_NEED_REPO||g_updaterState==UPDATER_AVAILABLE){g_updaterState=UPDATER_IDLE;g_updaterRepoEditing=FALSE;InvalidateRect(h,0,FALSE);return;}}
if(id>=UI_NAV_RENDER&&id<=UI_NAV_EDITOR){g_page=id-UI_NAV_RENDER;if(g_page==1){scanPreviews();populatePreviewList();}g_searchActive=FALSE;setPageVisible();layout(h);return;}if(id==UI_ADD){g_voxelWorldWipPopup=TRUE;InvalidateRect(h,0,FALSE);return;}if(id==UI_REMOVE){removeSelected();return;}if(id==UI_START){g_voxelWorldWipPopup=TRUE;InvalidateRect(h,0,FALSE);return;}if(id>=UI_JOB_BASE&&id<UI_PREVIEW_BASE){g_selectedJob=id-UI_JOB_BASE;InvalidateRect(h,0,FALSE);return;}if(id==UI_SEARCH){g_searchActive=TRUE;SetFocus(h);InvalidateRect(h,0,FALSE);return;}if(id==UI_TOGGLE){g_preRender=!g_preRender;if(g_previewCanvas)InvalidateRect(g_previewCanvas,0,FALSE);InvalidateRect(h,0,FALSE);return;}if(id>=UI_PREVIEW_BASE){int fi=id-UI_PREVIEW_BASE;if(fi>=0&&fi<g_filteredCount){g_selectedPreview=fi;loadPreviewIndex(g_filteredMap[fi]);}return;}if(id==UI_PREF_BROWSE){browseVoxels();return;}if(id==UI_PREF_LOCAL){g_voxelsFolder[0]=0;saveSettings();refreshRenderList();return;}if(id==UI_PREF_THREADS_MINUS){g_simultaneousRoomRenderThreads=clampiEarly(g_simultaneousRoomRenderThreads-1,1,g_maxRoomRenderThreads);saveSettings();InvalidateRect(h,0,FALSE);return;}if(id==UI_PREF_THREADS_PLUS){g_simultaneousRoomRenderThreads=clampiEarly(g_simultaneousRoomRenderThreads+1,1,g_maxRoomRenderThreads);saveSettings();InvalidateRect(h,0,FALSE);return;}if(id==UI_EDITOR_MAIN){launchMainEditor();return;}if(id==UI_EDITOR_VOXELS){g_page=1;scanPreviews();populatePreviewList();setPageVisible();layout(h);return;}}
static LRESULT __stdcall PreviewProc(HWND h,UINT m,WPARAM w,LPARAM l){
if(m==WM_ERASEBKGND)return 1;
if(m==WM_RBUTTONDOWN&&g_preRender){SetFocus(h);int x=LO16(l),y=HI16(l);g_rotationGizmoVisible=TRUE;g_gizmoX=x;g_gizmoY=y;g_draggingPreview=TRUE;g_dragLast.x=x;g_dragLast.y=y;SetCapture(h);InvalidateRect(h,0,FALSE);return 0;}
if(m==WM_LBUTTONDOWN&&g_preRender&&g_runtimePreviewReady){SetFocus(h);int axis=gizmoHitAxis(LO16(l),HI16(l));if(axis){g_rotatingGizmo=TRUE;g_gizmoAxis=axis;g_dragLast.x=LO16(l);g_dragLast.y=HI16(l);SetCapture(h);InvalidateRect(h,0,FALSE);return 0;}}
if(m==WM_MOUSEMOVE&&g_rotatingGizmo){int x=LO16(l),y=HI16(l),dx=x-g_dragLast.x,dy=y-g_dragLast.y;g_dragLast.x=x;g_dragLast.y=y;float d=(float)(dx-dy)*0.55f;if(g_gizmoAxis==1)g_previewRotX=wrapDeg(g_previewRotX+d);else if(g_gizmoAxis==2)g_previewRotY=wrapDeg(g_previewRotY+d);else if(g_gizmoAxis==3)g_previewRotZ=wrapDeg(g_previewRotZ+d);InvalidateRect(h,0,FALSE);return 0;}
if(m==WM_LBUTTONUP&&g_rotatingGizmo){g_rotatingGizmo=FALSE;g_gizmoAxis=0;ReleaseCapture();InvalidateRect(h,0,FALSE);return 0;}
if(m==WM_MOUSEMOVE&&g_draggingPreview){int x=LO16(l),y=HI16(l),dx=x-g_dragLast.x,dy=y-g_dragLast.y;g_dragLast.x=x;g_dragLast.y=y;if(g_runtimePreviewReady){g_previewCamX-=dx;g_previewCamY+=dy;}else{g_panX+=dx;g_panY+=dy;}g_gizmoX=x;g_gizmoY=y;InvalidateRect(h,0,FALSE);return 0;}
if(m==WM_RBUTTONUP){if(g_draggingPreview){g_draggingPreview=FALSE;ReleaseCapture();}InvalidateRect(h,0,FALSE);return 0;}
if(m==WM_KEYDOWN&&handlePreviewWasd(w))return 0;
if(m==WM_MOUSEWHEEL&&g_preRender){short d=(short)((w>>16)&0xffff);if((w&MK_CONTROL)!=0){float step=d>0?1.12f:(1.0f/1.12f);g_previewZoom*=step;if(g_previewZoom<0.25f)g_previewZoom=0.25f;if(g_previewZoom>8.0f)g_previewZoom=8.0f;InvalidateRect(h,0,FALSE);return 0;}if(g_runtimePreviewReady){movePreviewCameraLocal(0.0f,0.0f,d>0?60.0f:-60.0f);InvalidateRect(h,0,FALSE);return 0;}if(g_previewLayerCount>0||g_previewFinal){InvalidateRect(h,0,FALSE);return 0;}}
if(m==WM_PAINT){PAINTSTRUCT ps;HDC dc=BeginPaint(h,&ps);RECT r;GetClientRect(h,&r);if(g_preRender&&g_runtimePreviewReady){if(!drawGPUPreview(h,r))drawRuntimePreview(dc,r);drawRotationGizmo(dc);}else{HBRUSH b=CreateSolidBrush(RGBX(11,13,16));FillRect(dc,&r,b);DeleteObject(b);GpGraphics* gr=0;if(GdipCreateFromHDC(dc,&gr)==0){GdipSetInterpolationMode(gr,7);if(g_preRender&&g_previewLayerCount>0){GpImage* ref=0;for(int i=0;i<30&&!ref;i++)ref=g_previewLayers[i];UINT iw=1400,ih=800;if(ref){GdipGetImageWidth(ref,&iw);GdipGetImageHeight(ref,&ih);}int pad=24,aw=maxi(1,r.right-2*pad),ah=maxi(1,r.bottom-2*pad),dw=aw,dh=(int)((LONGLONG)dw*ih/iw);if(dh>ah){dh=ah;dw=(int)((LONGLONG)dh*iw/ih);}float zoom=g_previewZoom<0.10f?0.10f:(g_previewZoom>8.0f?8.0f:g_previewZoom);dw=(int)(dw*zoom);dh=(int)(dh*zoom);if(dw<1)dw=1;if(dh<1)dh=1;int bx=(r.right-dw)/2,by=(r.bottom-dh)/2;for(int z=29;z>=0;z--){if(!g_previewLayers[z])continue;int rel=15-z,ox=g_panX+(g_panX*rel)/55,oy=g_panY+(g_panY*rel)/55;GdipDrawImageRectI(gr,g_previewLayers[z],bx+ox,by+oy,dw,dh);}}else if(g_previewFinal){UINT iw=1400,ih=800;GdipGetImageWidth(g_previewFinal,&iw);GdipGetImageHeight(g_previewFinal,&ih);int pad=24,aw=maxi(1,r.right-2*pad),ah=maxi(1,r.bottom-2*pad),dw=aw,dh=(int)((LONGLONG)dw*ih/iw);if(dh>ah){dh=ah;dw=(int)((LONGLONG)dh*iw/ih);}float zoom=g_previewZoom<0.10f?0.10f:(g_previewZoom>8.0f?8.0f:g_previewZoom);dw=(int)(dw*zoom);dh=(int)(dh*zoom);if(dw<1)dw=1;if(dh<1)dh=1;GdipDrawImageRectI(gr,g_previewFinal,(r.right-dw)/2,(r.bottom-dh)/2,dw,dh);}GdipDeleteGraphics(gr);}}if(!g_previewFinal&&!g_previewLayerCount&&!g_runtimePreviewReady){SetBkMode(dc,TRANSPARENT);SetTextColor(dc,C_MUTED);SelectObject(dc,g_font13);RECT tx=r;DrawTextW(dc,L"Select a rendered room",-1,&tx,DT_CENTER|DT_VCENTER|DT_SINGLELINE);}EndPaint(h,&ps);return 0;}return DefWindowProcW(h,m,w,l);}

static void createControls(HWND h){HINSTANCE hi=GetModuleHandleW(0);g_previewCanvas=CreateWindowExW(0,L"REX_PREVIEW",L"",WS_CHILD,0,0,0,0,h,0,hi,0);scanPreviews();populatePreviewList();setPageVisible();layout(h);}
static void browseVoxels(){WCHAR display[260],path[MAX_PATHX];BROWSEINFOW bi;memset(&bi,0,sizeof(bi));bi.hwndOwner=g_main;bi.pszDisplayName=display;bi.lpszTitle=L"Select Rain World StreamingAssets\\Voxels folder";bi.ulFlags=BIF_USENEWUI|BIF_RETURNONLYFSDIRS;PIDLIST_ABSOLUTE id=SHBrowseForFolderW(&bi);if(id){if(SHGetPathFromIDListW(id,path)){wcpy(g_voxelsFolder,path,MAX_PATHX);saveSettings();refreshRenderList();}CoTaskMemFree(id);}}

static LRESULT __stdcall MainProc(HWND h,UINT m,WPARAM w,LPARAM l){switch(m){case WM_CREATE:g_main=h;writeStartup("wm_create");DragAcceptFiles(h,TRUE);writeStartup("wm_create_controls_begin");createControls(h);writeStartup("wm_create_controls_done");return 0;case WM_SIZE:layout(h);InvalidateRect(h,0,FALSE);return 0;case WM_GETMINMAXINFO:{MINMAXINFO* mm=(MINMAXINFO*)l;mm->ptMinTrackSize.x=1000;mm->ptMinTrackSize.y=650;return 0;}case WM_ERASEBKGND:return 1;case WM_PAINT:paintMain(h);return 0;case WM_DROPFILES:{HDROP d=(HDROP)w;DragFinish(d);g_voxelWorldWipPopup=TRUE;InvalidateRect(h,0,FALSE);return 0;}case WM_MOUSEMOVE:{int id=uiHit(h,LO16(l),HI16(l));if(id!=g_uiHover){g_uiHover=id;InvalidateRect(h,0,FALSE);}return 0;}case WM_LBUTTONDOWN:{SetFocus(h);int id=uiHit(h,LO16(l),HI16(l));g_uiPressed=id;if(id!=UI_SEARCH)g_searchActive=FALSE;SetCapture(h);InvalidateRect(h,0,FALSE);return 0;}case WM_LBUTTONUP:{int id=uiHit(h,LO16(l),HI16(l));int pressed=g_uiPressed;g_uiPressed=0;ReleaseCapture();if(id==pressed&&id!=UI_NONE)activateUi(h,id);InvalidateRect(h,0,FALSE);return 0;}case WM_MOUSEWHEEL:{short d=(short)((w>>16)&0xffff);POINT p;GetCursorPos(&p);ScreenToClient(h,&p);if(g_page==0&&ptIn(queueBox(h),p.x,p.y)){g_queueScroll=maxi(0,g_queueScroll+(d<0?1:-1));InvalidateRect(h,0,FALSE);return 0;}if(g_page==1&&ptIn(previewListBox(h),p.x,p.y)){g_previewScroll=maxi(0,g_previewScroll+(d<0?1:-1));InvalidateRect(h,0,FALSE);return 0;}break;}case WM_CHAR:if(g_updaterState==UPDATER_NEED_REPO&&g_updaterRepoEditing){WCHAR c=(WCHAR)w;int n=wlen(g_updaterRepoEdit);if(c==VK_BACK){if(n>0)g_updaterRepoEdit[n-1]=0;}else if(c>=32&&c<127&&n<1022){g_updaterRepoEdit[n]=c;g_updaterRepoEdit[n+1]=0;}InvalidateRect(h,0,FALSE);return 0;}if(g_page==1&&g_searchActive){WCHAR c=(WCHAR)w;int n=wlen(g_previewFilter);if(c==VK_BACK){if(n>0)g_previewFilter[n-1]=0;}else if(c>=32&&c<127&&n<254){g_previewFilter[n]=c;g_previewFilter[n+1]=0;}g_selectedPreview=-1;populatePreviewList();return 0;}break;case WM_KEYDOWN:if(g_voxelWorldWipPopup&&w==VK_ESCAPE){g_voxelWorldWipPopup=FALSE;InvalidateRect(h,0,FALSE);return 0;}if(g_page==1&&handlePreviewWasd(w))return 0;if(w==VK_ESCAPE){g_searchActive=FALSE;InvalidateRect(h,0,FALSE);return 0;}if(w==VK_DELETE&&g_page==0){removeSelected();return 0;}return 0;case MSG_PROGRESS:{ProgressPayload* p=(ProgressPayload*)l;if(p){g_stepProgress=p->step;g_overallProgress=p->overall;g_currentJob=p->job;wcpy(g_status,p->status,256);HeapFree(GetProcessHeap(),0,p);InvalidateRect(h,0,FALSE);}return 0;}case MSG_JOB_DONE:refreshRenderList();return 0;case MSG_RESCAN_PREVIEWS:scanPreviews();populatePreviewList();return 0;case MSG_UPDATER_INIT:writeStartup("updater_init_begin");initUpdater();writeStartup("updater_init_done");startUpdaterCheck();InvalidateRect(h,0,FALSE);return 0;case MSG_UPDATER_REFRESH:InvalidateRect(h,0,FALSE);return 0;case MSG_ALL_DONE:g_rendering=FALSE;if(w){wcpy(g_status,L"Stopped - check the exporter log",256);}else{wcpy(g_status,L"All renders complete",256);g_stepProgress=100;g_roomProgress=100;g_overallProgress=100;}InvalidateRect(h,0,FALSE);return 0;case WM_TIMER:if(w==77){pollRender();return 0;}if(w==88){pollUpdaterCheck();return 0;}if(w==89){pollUpdaterDownload();return 0;}if(w==90){KillTimer(h,90);PostMessageW(h,WM_CLOSE,0,0);return 0;}if(w==91){pollEditorLoading();return 0;}break;case WM_DESTROY:saveSettings();for(int i=0;i<g_jobCount;i++){if(g_jobs[i].process){CloseHandle(g_jobs[i].process);g_jobs[i].process=0;}}KillTimer(h,77);KillTimer(h,88);KillTimer(h,89);KillTimer(h,90);KillTimer(h,91);if(g_editorBuildProcess){CloseHandle(g_editorBuildProcess);g_editorBuildProcess=0;}if(g_editorDependencyProcess){CloseHandle(g_editorDependencyProcess);g_editorDependencyProcess=0;}if(g_editorProcess){CloseHandle(g_editorProcess);g_editorProcess=0;}if(g_updaterCheckProcess){CloseHandle(g_updaterCheckProcess);g_updaterCheckProcess=0;}if(g_updaterDownloadProcess){CloseHandle(g_updaterDownloadProcess);g_updaterDownloadProcess=0;}destroyMainBackbuffer();destroyGL();unloadPreview();PostQuitMessage(0);return 0;}return DefWindowProcW(h,m,w,l);}

static void initPaths(){
    WCHAR exe[MAX_PATHX];GetModuleFileNameW(0,exe,MAX_PATHX);wcpy(g_selfExe,exe,MAX_PATHX);WCHAR* s=wlast(exe,'\\');if(s)*s=0;
    resolveRexRoot(exe,g_appDir,MAX_PATHX);
    // Delete only obsolete launch wrappers from previous experimental releases.
    // Never delete Editor\BuildEditorImGui.bat (the legitimate build script).
    {WCHAR obsolete[MAX_PATHX];
     joinPath(obsolete,MAX_PATHX,g_appDir,L"ABRIR_REX.bat");DeleteFileW(obsolete);
     joinPath(obsolete,MAX_PATHX,g_appDir,L"REX_STUDIO_SAFE_LAUNCH.bat");DeleteFileW(obsolete);}
    joinPath(g_exporterRoot,MAX_PATHX,g_appDir,L"Exporter");
    WCHAR local[MAX_PATHX]; local[0]=0;
    DWORD got=GetEnvironmentVariableW(L"LOCALAPPDATA",local,MAX_PATHX);
    if(got>0 && got<MAX_PATHX){
        WCHAR cfgDir[MAX_PATHX]; joinPath(cfgDir,MAX_PATHX,local,L"REX");ensureDirRecursive(cfgDir);joinPath(cfgDir,MAX_PATHX,cfgDir,L"Studio");
        CreateDirectoryW(cfgDir,0);
        joinPath(g_settingsPath,MAX_PATHX,cfgDir,L"settings.ini");
    }else{
        joinPath(g_settingsPath,MAX_PATHX,g_appDir,L"settings.ini");
    }
    joinPath(g_renderLogPath,MAX_PATHX,g_appDir,L"studio_render.log");
    joinPath(g_startupLogPath,MAX_PATHX,g_appDir,L"startup.log");
    WCHAR local2[MAX_PATHX];local2[0]=0;if(GetEnvironmentVariableW(L"LOCALAPPDATA",local2,MAX_PATHX)){WCHAR base[MAX_PATHX];joinPath(base,MAX_PATHX,local2,L"REX");ensureDirRecursive(base);joinPath(g_updaterRoot,MAX_PATHX,base,L"Updater");ensureDirRecursive(g_updaterRoot);}else{joinPath(g_updaterRoot,MAX_PATHX,g_appDir,L"UpdaterData");ensureDirRecursive(g_updaterRoot);}
    joinPath(g_updaterRepoFile,MAX_PATHX,g_updaterRoot,L"github_repo.txt");joinPath(g_updaterCommitFile,MAX_PATHX,g_updaterRoot,L"installed_release_tag_v1.txt");joinPath(g_updaterApplyErrorFile,MAX_PATHX,g_updaterRoot,L"apply_update_error.txt");
}

extern "C" void WinMainCRTStartup(){
    initPaths();writeStartup("entry");
    SetProcessDPIAware();writeStartup("dpi_ok");
    CoInitializeEx(0,COINIT_APARTMENTTHREADED);writeStartup("com_ok");
    loadSettings();writeStartup("settings_ok");
    GdiplusStartupInput gi;memset(&gi,0,sizeof(gi));gi.GdiplusVersion=1;GdiplusStartup(&g_gdiplusToken,&gi,0);writeStartup("gdiplus_ok");
    g_font10=makeFont(14,FW_NORMAL);g_font11=makeFont(16,FW_NORMAL);g_font13=makeFont(19,FW_SEMIBOLD);g_font18=makeFont(26,FW_SEMIBOLD);g_font28=makeFont(34,FW_BOLD);writeStartup("fonts_ok");
    g_brushBg=CreateSolidBrush(C_BG);g_brushPanel=CreateSolidBrush(C_PANEL);g_brushEdit=CreateSolidBrush(C_PANEL2);writeStartup("brushes_ok");
    HINSTANCE hi=GetModuleHandleW(0);HICON appIcon=LoadIconW(hi,(LPCWSTR)(ULONG_PTR)101);WNDCLASSEXW wc;memset(&wc,0,sizeof(wc));wc.cbSize=sizeof(wc);wc.lpfnWndProc=MainProc;wc.hInstance=hi;wc.hIcon=appIcon;wc.hIconSm=appIcon;wc.hCursor=LoadCursorW(0,IDC_ARROW);wc.hbrBackground=g_brushBg;wc.lpszClassName=L"REX_STUDIO";RegisterClassExW(&wc);WNDCLASSEXW wp=wc;wp.style|=CS_OWNDC;wp.lpfnWndProc=PreviewProc;wp.hbrBackground=0;wp.lpszClassName=L"REX_PREVIEW";RegisterClassExW(&wp);writeStartup("classes_ok");
    HWND h=CreateWindowExW(WS_EX_ACCEPTFILES,L"REX_STUDIO",L"Rain Editor Xtreme Studio",WS_OVERLAPPEDWINDOW|WS_CLIPCHILDREN,80,50,1600,900,0,0,hi,0);if(!h){writeStartup("create_window_failed");MessageBoxW(0,L"Could not create the application window.",L"Rain Editor Xtreme",MB_OK|MB_ICONERROR);return;}if(appIcon){SendMessageW(h,0x0080,1,(LPARAM)appIcon);SendMessageW(h,0x0080,0,(LPARAM)appIcon);}writeStartup("window_created");
    ShowWindow(h,SW_SHOW);UpdateWindow(h);writeStartup("window_shown");PostMessageW(h,MSG_UPDATER_INIT,0,0);
    MSG msg;while(GetMessageW(&msg,0,0,0)>0){TranslateMessage(&msg);DispatchMessageW(&msg);}writeStartup("message_loop_exit");
    destroyGL();unloadPreview();if(g_gdiplusToken)GdiplusShutdown(g_gdiplusToken);if(g_font10)DeleteObject(g_font10);if(g_font11)DeleteObject(g_font11);if(g_font13)DeleteObject(g_font13);if(g_font18)DeleteObject(g_font18);if(g_font28)DeleteObject(g_font28);if(g_brushBg)DeleteObject(g_brushBg);if(g_brushPanel)DeleteObject(g_brushPanel);if(g_brushEdit)DeleteObject(g_brushEdit);CoUninitialize();ExitProcess(0);
}
