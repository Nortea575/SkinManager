#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <chrono>
#include <cstdint>
#include <iostream>
#include <string_view>
#include <vector>

#pragma comment(lib, "windowsapp.lib")
#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "user32.lib")

using namespace winrt;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace std::chrono_literals;
using Clock = std::chrono::steady_clock;
using Ticks = std::chrono::duration<int64_t, std::ratio<1, 10000000>>;

struct Target {
    HWND host;
    DWORD pid;
    const wchar_t* title;
    const wchar_t* renderer;
    int width, height;
    HWND child;

    bool matches(HWND handle, const wchar_t* expected, HWND parent) const {
        DWORD owner{};
        wchar_t cls[128]{};
        RECT client{}, outer{};
        return handle && GetWindowThreadProcessId(handle, &owner) && owner == pid &&
            GetParent(handle) == parent && GetClassNameW(handle, cls, 128) && wcscmp(cls, expected) == 0 &&
            IsWindowVisible(handle) && !MonitorFromWindow(handle, MONITOR_DEFAULTTONULL) &&
            GetClientRect(handle, &client) && client.right == width && client.bottom == height &&
            GetWindowRect(handle, &outer) && outer.right - outer.left == width && outer.bottom - outer.top == height;
    }

    bool valid() const {
        wchar_t name[64]{};
        return matches(host, L"WPEOverlappedWallpaper", nullptr) && GetForegroundWindow() != host &&
               GetWindowTextW(host, name, 64) && wcscmp(name, title) == 0 && matches(child, renderer, host);
    }
};

static void writeAll(HANDLE pipe, const void* data, DWORD size) {
    auto bytes = static_cast<const uint8_t*>(data);
    while (size != 0) {
        DWORD sent{};
        check_bool(WriteFile(pipe, bytes, size, &sent, nullptr));
        if (sent == 0) throw hresult_error(HRESULT_FROM_WIN32(ERROR_BROKEN_PIPE));
        size -= sent;
        bytes += sent;
    }
}

static int capture(const Target& target, int64_t duration, int fps, HANDLE pipe) {
    if (!target.valid()) return 3;
    if (!GraphicsCaptureSession::IsSupported()) return 4;
    auto factory = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
    GraphicsCaptureItem item{nullptr};
    check_hresult(factory->CreateForWindow(target.host, guid_of<GraphicsCaptureItem>(), put_abi(item)));
    auto size = item.Size();
    if (size.Width != target.width || size.Height != target.height || !target.valid()) return 3;

    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        nullptr, 0, D3D11_SDK_VERSION, device.put(), nullptr, context.put()));
    com_ptr<IInspectable> inspect;
    check_hresult(CreateDirect3D11DeviceFromDXGIDevice(device.as<IDXGIDevice>().get(), inspect.put()));
    auto pool = Direct3D11CaptureFramePool::CreateFreeThreaded(inspect.as<Direct3D11::IDirect3DDevice>(),
        DirectXPixelFormat::B8G8R8A8UIntNormalized, 3, size);
    auto session = pool.CreateCaptureSession(item);
    session.IsCursorCaptureEnabled(false);
    if (session.IsCursorCaptureEnabled()) return 4;

    const auto rowBytes = size_t(size.Width) * 4;
    std::vector<uint8_t> pixels(rowBytes * size.Height);
    com_ptr<ID3D11Texture2D> staging;
    int64_t start = 0, lastBucket = -1;
    session.StartCapture();
    auto deadline = Clock::now() + 5s;
    while (Clock::now() < deadline) {
        auto frame = pool.TryGetNextFrame();
        if (!frame) { Sleep(2); continue; }
        const auto content = frame.ContentSize();
        if (content.Width != target.width || content.Height != target.height || !target.valid()) return 3;
        const int64_t timestamp = frame.SystemRelativeTime().count();
        if (lastBucket < 0) {
            start = timestamp;
            deadline = Clock::now() + std::chrono::duration_cast<Clock::duration>(Ticks(duration));
        }
        const int64_t elapsed = timestamp - start;
        if (duration && elapsed >= duration) break;
        const auto bucket = elapsed * fps / 10000000;
        if (bucket <= lastBucket) { frame.Close(); continue; }

        auto access = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        com_ptr<ID3D11Texture2D> source;
        check_hresult(access->GetInterface(__uuidof(ID3D11Texture2D), source.put_void()));
        D3D11_TEXTURE2D_DESC desc{};
        source->GetDesc(&desc);
        if (desc.Width != UINT(size.Width) || desc.Height != UINT(size.Height) ||
            desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM) return 3;
        if (!staging) {
            desc.BindFlags = desc.MiscFlags = 0;
            desc.Usage = D3D11_USAGE_STAGING;
            desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            check_hresult(device->CreateTexture2D(&desc, nullptr, staging.put()));
        }
        context->CopyResource(staging.get(), source.get());
        D3D11_MAPPED_SUBRESOURCE mapped{};
        check_hresult(context->Map(staging.get(), 0, D3D11_MAP_READ, 0, &mapped));
        for (int y = 0; y < size.Height; ++y)
            memcpy(pixels.data() + rowBytes * y,
                   static_cast<uint8_t*>(mapped.pData) + size_t(y) * mapped.RowPitch, rowBytes);
        context->Unmap(staging.get(), 0);
        frame.Close();

        // Pipe records are WGC elapsed time in 100 ns units followed by tightly packed BGRA8.
        writeAll(pipe, &elapsed, sizeof(elapsed));
        writeAll(pipe, pixels.data(), static_cast<DWORD>(pixels.size()));
        lastBucket = bucket;
        if (duration == 0) break;
    }
    session.Close();
    pool.Close();
    if (lastBucket < 0) return 5;
    return target.valid() ? 0 : 3;
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 9) return 2;
    try {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        Target target{reinterpret_cast<HWND>(std::stoull(argv[1])), std::stoul(argv[2]), argv[3],
                      argv[4], std::stoi(argv[5]), std::stoi(argv[6]), nullptr};
        const auto duration = std::stoll(argv[7]);
        const auto fps = std::stoi(argv[8]);
        const std::wstring_view name = target.title;
        const std::wstring_view renderer = target.renderer;
        const auto pipe = GetStdHandle(STD_OUTPUT_HANDLE);
        if (!target.host || !target.pid || !name.starts_with(L"SM300-") || name.size() != 38 ||
            name.find_first_not_of(L"0123456789abcdef", 6) != std::wstring_view::npos ||
            (renderer != L"WPEDesktopDX11Window" && renderer != L"WPEDesktopCEFWindow") ||
            target.width < 2 || target.width > 16000 || target.height < 2 || target.height > 16000 ||
            int64_t(target.width) * target.height > 50000000 || duration < 0 || duration > 864000000000LL ||
            fps < 1 || fps > 120 || GetFileType(pipe) != FILE_TYPE_PIPE) return 2;
        target.child = FindWindowExW(target.host, nullptr, target.renderer, nullptr);
        init_apartment(apartment_type::multi_threaded);
        return capture(target, duration, fps, pipe);
    } catch (const hresult_error& e) {
        std::cerr << std::hex << static_cast<uint32_t>(e.code().value);
        return 6;
    } catch (const std::exception& e) {
        std::cerr << e.what();
        return 7;
    }
}
