#include <windows.h>
#include <shobjidl.h>
#include <thumbcache.h>
#include <wrl.h>
#include <algorithm>
#include <cstdint>
#include <cstring>
#include <memory>
#include <new>

using Microsoft::WRL::ClassicCom;
using Microsoft::WRL::ComPtr;
using Microsoft::WRL::InProc;
using Microsoft::WRL::Make;
using Microsoft::WRL::Module;
using Microsoft::WRL::RuntimeClass;
using Microsoft::WRL::RuntimeClassFlags;

namespace
{
    constexpr CLSID ProviderId = { 0x10c441ef, 0xbe4d, 0x4ed6, { 0x9d, 0x38, 0xc5, 0xe4, 0xd7, 0x51, 0x6f, 0x7a } };
    constexpr char ThumbnailName[] = "thumbnail.bmp";
    constexpr UINT MaxEdge = 512;
    constexpr DWORD MaxBitmapBytes = 54 + MaxEdge * MaxEdge * 3;

    HRESULT ReadExact(IStream* stream, void* buffer, ULONG count)
    {
        ULONG read = 0;
        HRESULT hr = stream->Read(buffer, count, &read);
        if (FAILED(hr))
            return hr;
        return read == count ? S_OK : STG_E_READFAULT;
    }

    template<typename T>
    T ReadNumber(const BYTE* bytes)
    {
        T result;
        std::memcpy(&result, bytes, sizeof(result));
        return result;
    }

    // NicePrint writes the BMP as the first ZIP entry, stored without compression.
    // Read only that entry. The rest of the snapshot can be gigabytes long.
    HRESULT ReadPreview(IStream* stream, std::unique_ptr<BYTE[]>& bitmap, DWORD& size)
    {
        LARGE_INTEGER start{};
        HRESULT hr = stream->Seek(start, STREAM_SEEK_SET, nullptr);
        if (FAILED(hr))
            return hr;

        BYTE header[30];
        hr = ReadExact(stream, header, sizeof(header));
        if (FAILED(hr))
            return hr;
        size = ReadNumber<DWORD>(header + 18);
        WORD flags = ReadNumber<WORD>(header + 6);
        if (ReadNumber<DWORD>(header) != 0x04034b50 || (flags & ~0x0800) != 0 ||
            ReadNumber<WORD>(header + 8) != 0 || ReadNumber<DWORD>(header + 22) != size ||
            size < 54 || size > MaxBitmapBytes ||
            ReadNumber<WORD>(header + 26) != sizeof(ThumbnailName) - 1)
            return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);

        char name[sizeof(ThumbnailName) - 1];
        hr = ReadExact(stream, name, sizeof(name));
        if (FAILED(hr))
            return hr;
        if (std::memcmp(name, ThumbnailName, sizeof(name)) != 0)
            return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);

        LARGE_INTEGER extra{};
        extra.QuadPart = ReadNumber<WORD>(header + 28);
        if (extra.QuadPart != 0)
        {
            hr = stream->Seek(extra, STREAM_SEEK_CUR, nullptr);
            if (FAILED(hr))
                return hr;
        }

        bitmap.reset(new (std::nothrow) BYTE[size]);
        return bitmap ? ReadExact(stream, bitmap.get(), size) : E_OUTOFMEMORY;
    }

    HRESULT ScalePreview(const BYTE* bytes, DWORD size, UINT edge, HBITMAP* result)
    {
        DWORD offset = ReadNumber<DWORD>(bytes + 10);
        BITMAPINFO source{};
        auto& header = source.bmiHeader;
        std::memcpy(&header, bytes + 14, sizeof(header));
        if (ReadNumber<WORD>(bytes) != 0x4d42 || offset < 54 || offset > size ||
            header.biSize != sizeof(header) || header.biWidth <= 0 || header.biWidth > static_cast<LONG>(MaxEdge) ||
            header.biHeight <= 0 || header.biHeight > static_cast<LONG>(MaxEdge) || header.biPlanes != 1 ||
            header.biBitCount != 24 || header.biCompression != BI_RGB)
            return HRESULT_FROM_WIN32(ERROR_INVALID_DATA);

        UINT width = header.biWidth;
        UINT height = header.biHeight;
        UINT stride = (width * 3 + 3) & ~3u;
        if (stride * height > size - offset)
            return HRESULT_FROM_WIN32(ERROR_INVALID_DATA);
        header.biSizeImage = stride * height;
        header.biClrUsed = 0;
        header.biClrImportant = 0;

        UINT longSide = std::max(width, height);
        edge = std::min(edge, longSide);
        int scaledWidth = std::max(1u, (width * edge + longSide / 2) / longSide);
        int scaledHeight = std::max(1u, (height * edge + longSide / 2) / longSide);
        BITMAPINFO target{};
        target.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        target.bmiHeader.biWidth = scaledWidth;
        target.bmiHeader.biHeight = -scaledHeight;
        target.bmiHeader.biPlanes = 1;
        target.bmiHeader.biBitCount = 32;

        HDC dc = CreateCompatibleDC(nullptr);
        if (!dc)
            return E_OUTOFMEMORY;

        void* pixels = nullptr;
        HBITMAP dib = CreateDIBSection(dc, &target, DIB_RGB_COLORS, &pixels, nullptr, 0);
        if (!dib)
        {
            DeleteDC(dc);
            return E_OUTOFMEMORY;
        }

        HGDIOBJ previous = SelectObject(dc, dib);
        int copied = GDI_ERROR;
        if (previous && previous != HGDI_ERROR)
        {
            SetStretchBltMode(dc, HALFTONE);
            SetBrushOrgEx(dc, 0, 0, nullptr);
            copied = StretchDIBits(dc, 0, 0, scaledWidth, scaledHeight, 0, 0, width, height,
                bytes + offset, &source, DIB_RGB_COLORS, SRCCOPY);
            SelectObject(dc, previous);
        }
        DeleteDC(dc);
        if (copied == GDI_ERROR || copied == 0)
        {
            DeleteObject(dib);
            return E_FAIL;
        }
        *result = dib;
        return S_OK;
    }

    class ThumbnailProvider final : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IThumbnailProvider, IInitializeWithStream>
    {
    public:
        IFACEMETHODIMP Initialize(IStream* stream, DWORD) override
        {
            if (!stream)
                return E_INVALIDARG;
            if (stream_)
                return HRESULT_FROM_WIN32(ERROR_ALREADY_INITIALIZED);
            stream_ = stream;
            return S_OK;
        }

        IFACEMETHODIMP GetThumbnail(UINT edge, HBITMAP* bitmap, WTS_ALPHATYPE* alpha) override
        {
            if (!bitmap || !alpha)
                return E_POINTER;
            *bitmap = nullptr;
            *alpha = WTSAT_RGB;
            if (!stream_ || edge == 0)
                return E_INVALIDARG;
            std::unique_ptr<BYTE[]> bytes;
            DWORD size = 0;
            HRESULT hr = ReadPreview(stream_.Get(), bytes, size);
            return FAILED(hr) ? hr : ScalePreview(bytes.get(), size, edge, bitmap);
        }

    private:
        ComPtr<IStream> stream_;
    };

    class Factory final : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IClassFactory>
    {
    public:
        IFACEMETHODIMP CreateInstance(IUnknown* outer, REFIID iid, void** result) override
        {
            if (!result)
                return E_POINTER;
            *result = nullptr;
            if (outer)
                return CLASS_E_NOAGGREGATION;
            auto provider = Make<ThumbnailProvider>();
            return provider ? provider.CopyTo(iid, result) : E_OUTOFMEMORY;
        }

        IFACEMETHODIMP LockServer(BOOL lock) override
        {
            auto& module = Module<InProc>::GetModule();
            if (lock)
                module.IncrementObjectCount();
            else
                module.DecrementObjectCount();
            return S_OK;
        }
    };
}

STDAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void** result)
{
    if (!result)
        return E_POINTER;
    *result = nullptr;
    if (clsid != ProviderId)
        return CLASS_E_CLASSNOTAVAILABLE;
    Module<InProc>::Create();
    auto factory = Make<Factory>();
    return factory ? factory.CopyTo(iid, result) : E_OUTOFMEMORY;
}

STDAPI DllCanUnloadNow()
{
    return Module<InProc>::GetModule().GetObjectCount() == 0 ? S_OK : S_FALSE;
}
