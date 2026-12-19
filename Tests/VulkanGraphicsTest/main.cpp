#define VK_USE_PLATFORM_WIN32_KHR
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <Windows.h>
#include <vulkan/vulkan.h>
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <numeric>
#include <vector>

enum class WindowMode { Windowed, Borderless, Exclusive };

static LRESULT CALLBACK WindowProc(HWND window, UINT message, WPARAM w, LPARAM l)
{
    if (message == WM_CLOSE || (message == WM_KEYDOWN && w == VK_ESCAPE)) {
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(window, message, w, l);
}
static void Check(VkResult result) { if (result != VK_SUCCESS && result != VK_SUBOPTIMAL_KHR) { std::printf("Vulkan error %d\n", result); std::exit(3); } }

static bool HasExclusiveExtension(VkPhysicalDevice device)
{
    uint32_t count = 0;
    Check(vkEnumerateDeviceExtensionProperties(device, nullptr, &count, nullptr));
    if (!count) return false;
    std::vector<VkExtensionProperties> extensions(count);
    Check(vkEnumerateDeviceExtensionProperties(device, nullptr, &count, extensions.data()));
    return std::any_of(extensions.begin(), extensions.end(), [](const VkExtensionProperties& extension) {
        return std::strcmp(extension.extensionName, VK_EXT_FULL_SCREEN_EXCLUSIVE_EXTENSION_NAME) == 0;
    });
}

static int ExclusiveUnavailable(const char* reason)
{
    std::fprintf(stderr, "PRESENTATION api=Vulkan mode=exclusive state=unavailable reason=%s\n", reason);
    return 5;
}

int main(int argc, char** argv)
{
    WindowMode mode = WindowMode::Windowed;
    unsigned long durationMs = 16000;
    for (int i = 1; i < argc; ++i) {
        if (std::strcmp(argv[i], "--exclusive") == 0 && mode == WindowMode::Windowed)
            mode = WindowMode::Exclusive;
        else if (std::strcmp(argv[i], "--borderless") == 0 && mode == WindowMode::Windowed)
            mode = WindowMode::Borderless;
        else if (std::strcmp(argv[i], "--duration-ms") == 0 && i + 1 < argc) {
            const char* value = argv[++i];
            char* end = nullptr;
            durationMs = std::strtoul(value, &end, 10);
            if (*value >= '0' && *value <= '9' && *end == '\0' && durationMs > 0 && durationMs <= 600000)
                continue;
            std::fprintf(stderr, "--duration-ms must be between 1 and 600000\n");
            return 2;
        } else {
            std::fprintf(stderr, "Usage: VulkanGraphicsTest [--borderless | --exclusive] [--duration-ms N]\n");
            return 2;
        }
    }
    const bool exclusive = mode == WindowMode::Exclusive;
    const bool fullscreen = mode != WindowMode::Windowed;
    if (fullscreen) SetProcessDPIAware();

    HINSTANCE application = GetModuleHandleW(nullptr);
    WNDCLASSW wc = {}; wc.hInstance = application; wc.lpszClassName = L"TrayTemps.Vulkan.Test"; wc.lpfnWndProc = WindowProc;
    RegisterClassW(&wc);
    const POINT origin = { 0, 0 };
    const HMONITOR monitor = MonitorFromPoint(origin, MONITOR_DEFAULTTOPRIMARY);
    MONITORINFO monitorInfo = {}; monitorInfo.cbSize = sizeof(monitorInfo);
    if (fullscreen && !GetMonitorInfoW(monitor, &monitorInfo)) return 2;
    const RECT bounds = fullscreen ? monitorInfo.rcMonitor : RECT{ 100, 100, 900, 700 };
    HWND window = CreateWindowW(wc.lpszClassName, L"TrayTemps Vulkan controlled target",
        (fullscreen ? WS_POPUP : WS_OVERLAPPEDWINDOW) | WS_VISIBLE,
        bounds.left, bounds.top, bounds.right - bounds.left, bounds.bottom - bounds.top,
        nullptr, nullptr, application, nullptr);
    if (!window) return 2;
    const char* extensions[] = { VK_KHR_SURFACE_EXTENSION_NAME, VK_KHR_WIN32_SURFACE_EXTENSION_NAME, VK_KHR_GET_SURFACE_CAPABILITIES_2_EXTENSION_NAME };
    VkApplicationInfo applicationInfo = {}; applicationInfo.sType = VK_STRUCTURE_TYPE_APPLICATION_INFO;
    applicationInfo.apiVersion = exclusive ? VK_API_VERSION_1_1 : VK_API_VERSION_1_0;
    VkInstanceCreateInfo instanceInfo = {}; instanceInfo.sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO;
    instanceInfo.pApplicationInfo = &applicationInfo;
    instanceInfo.enabledExtensionCount = exclusive ? 3 : 2; instanceInfo.ppEnabledExtensionNames = extensions;
    VkInstance instance;
    VkResult createInstance = vkCreateInstance(&instanceInfo, nullptr, &instance);
    if (exclusive && (createInstance == VK_ERROR_EXTENSION_NOT_PRESENT || createInstance == VK_ERROR_INCOMPATIBLE_DRIVER))
        return ExclusiveUnavailable("Vulkan 1.1 and VK_KHR_get_surface_capabilities2 are required");
    Check(createInstance);
    VkWin32SurfaceCreateInfoKHR surfaceInfo = {}; surfaceInfo.sType = VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR; surfaceInfo.hinstance = application; surfaceInfo.hwnd = window;
    VkSurfaceKHR surface; Check(vkCreateWin32SurfaceKHR(instance, &surfaceInfo, nullptr, &surface));
    uint32_t count = 0; Check(vkEnumeratePhysicalDevices(instance, &count, nullptr));
    std::vector<VkPhysicalDevice> devices(count); Check(vkEnumeratePhysicalDevices(instance, &count, devices.data()));
    VkSurfaceFullScreenExclusiveWin32InfoEXT win32Exclusive = {};
    win32Exclusive.sType = VK_STRUCTURE_TYPE_SURFACE_FULL_SCREEN_EXCLUSIVE_WIN32_INFO_EXT;
    win32Exclusive.hmonitor = monitor;
    VkSurfaceFullScreenExclusiveInfoEXT exclusiveInfo = {};
    exclusiveInfo.sType = VK_STRUCTURE_TYPE_SURFACE_FULL_SCREEN_EXCLUSIVE_INFO_EXT;
    exclusiveInfo.pNext = &win32Exclusive;
    exclusiveInfo.fullScreenExclusive = VK_FULL_SCREEN_EXCLUSIVE_APPLICATION_CONTROLLED_EXT;
    VkPhysicalDeviceSurfaceInfo2KHR surfaceDetails = {};
    surfaceDetails.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_SURFACE_INFO_2_KHR;
    surfaceDetails.pNext = &exclusiveInfo;
    surfaceDetails.surface = surface;
    auto getSurfaceCapabilities2 = reinterpret_cast<PFN_vkGetPhysicalDeviceSurfaceCapabilities2KHR>(
        vkGetInstanceProcAddr(instance, "vkGetPhysicalDeviceSurfaceCapabilities2KHR"));
    VkPhysicalDevice physical = VK_NULL_HANDLE; uint32_t family = 0;
    for (auto candidate : devices) {
        if (exclusive) {
            if (!HasExclusiveExtension(candidate) || !getSurfaceCapabilities2) continue;
            VkPhysicalDeviceProperties properties = {};
            vkGetPhysicalDeviceProperties(candidate, &properties);
            if (properties.apiVersion < VK_API_VERSION_1_1) continue;
            VkSurfaceCapabilitiesFullScreenExclusiveEXT fullscreenCaps = {};
            fullscreenCaps.sType = VK_STRUCTURE_TYPE_SURFACE_CAPABILITIES_FULL_SCREEN_EXCLUSIVE_EXT;
            VkSurfaceCapabilities2KHR caps = {};
            caps.sType = VK_STRUCTURE_TYPE_SURFACE_CAPABILITIES_2_KHR;
            caps.pNext = &fullscreenCaps;
            if (getSurfaceCapabilities2(candidate, &surfaceDetails, &caps) != VK_SUCCESS ||
                !fullscreenCaps.fullScreenExclusiveSupported) continue;
        }
        uint32_t n = 0; vkGetPhysicalDeviceQueueFamilyProperties(candidate, &n, nullptr);
        std::vector<VkQueueFamilyProperties> properties(n); vkGetPhysicalDeviceQueueFamilyProperties(candidate, &n, properties.data());
        for (uint32_t i = 0; i < n; ++i) { VkBool32 present = false; Check(vkGetPhysicalDeviceSurfaceSupportKHR(candidate, i, surface, &present)); if (present && (properties[i].queueFlags & VK_QUEUE_GRAPHICS_BIT)) { physical = candidate; family = i; break; } }
        if (physical) break;
    }
    if (!physical) {
        vkDestroySurfaceKHR(instance, surface, nullptr);
        vkDestroyInstance(instance, nullptr);
        DestroyWindow(window);
        return exclusive ? ExclusiveUnavailable("no compatible device and surface support VK_EXT_full_screen_exclusive") : 4;
    }
    float priority = 1;
    VkDeviceQueueCreateInfo queueInfo = {}; queueInfo.sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO; queueInfo.queueFamilyIndex = family; queueInfo.queueCount = 1; queueInfo.pQueuePriorities = &priority;
    const char* deviceExtensions[] = { VK_KHR_SWAPCHAIN_EXTENSION_NAME, VK_EXT_FULL_SCREEN_EXCLUSIVE_EXTENSION_NAME };
    VkDeviceCreateInfo deviceInfo = {}; deviceInfo.sType = VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO; deviceInfo.queueCreateInfoCount = 1; deviceInfo.pQueueCreateInfos = &queueInfo; deviceInfo.enabledExtensionCount = exclusive ? 2 : 1; deviceInfo.ppEnabledExtensionNames = deviceExtensions;
    VkDevice device; Check(vkCreateDevice(physical, &deviceInfo, nullptr, &device));
    VkQueue queue; vkGetDeviceQueue(device, family, 0, &queue);
    VkSurfaceCapabilitiesKHR capabilities; Check(vkGetPhysicalDeviceSurfaceCapabilitiesKHR(physical, surface, &capabilities));
    if (fullscreen && !(capabilities.supportedUsageFlags & VK_IMAGE_USAGE_TRANSFER_DST_BIT)) {
        vkDestroyDevice(device, nullptr);
        vkDestroySurfaceKHR(instance, surface, nullptr);
        vkDestroyInstance(instance, nullptr);
        DestroyWindow(window);
        std::fprintf(stderr, "Vulkan fullscreen surface does not support clear-color operations\n");
        return 5;
    }
    Check(vkGetPhysicalDeviceSurfaceFormatsKHR(physical, surface, &count, nullptr)); std::vector<VkSurfaceFormatKHR> formats(count); Check(vkGetPhysicalDeviceSurfaceFormatsKHR(physical, surface, &count, formats.data()));
    Check(vkGetPhysicalDeviceSurfacePresentModesKHR(physical, surface, &count, nullptr)); std::vector<VkPresentModeKHR> modes(count); Check(vkGetPhysicalDeviceSurfacePresentModesKHR(physical, surface, &count, modes.data()));
    VkSwapchainCreateInfoKHR swapInfo = {}; swapInfo.sType = VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR; swapInfo.surface = surface;
    swapInfo.pNext = exclusive ? &exclusiveInfo : nullptr;
    swapInfo.minImageCount = capabilities.minImageCount; swapInfo.imageFormat = formats[0].format == VK_FORMAT_UNDEFINED ? VK_FORMAT_B8G8R8A8_UNORM : formats[0].format; swapInfo.imageColorSpace = formats[0].colorSpace;
    swapInfo.imageExtent = capabilities.currentExtent; if (swapInfo.imageExtent.width == UINT32_MAX) swapInfo.imageExtent = { 800, 600 };
    swapInfo.imageArrayLayers = 1; swapInfo.imageUsage = fullscreen ? VK_IMAGE_USAGE_TRANSFER_DST_BIT : VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT; swapInfo.imageSharingMode = VK_SHARING_MODE_EXCLUSIVE; swapInfo.preTransform = capabilities.currentTransform;
    swapInfo.compositeAlpha = VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR; swapInfo.clipped = VK_TRUE;
    swapInfo.presentMode = !fullscreen && std::find(modes.begin(), modes.end(), VK_PRESENT_MODE_IMMEDIATE_KHR) != modes.end() ? VK_PRESENT_MODE_IMMEDIATE_KHR : VK_PRESENT_MODE_FIFO_KHR;
    VkSwapchainKHR swap; Check(vkCreateSwapchainKHR(device, &swapInfo, nullptr, &swap));
    Check(vkGetSwapchainImagesKHR(device, swap, &count, nullptr)); std::vector<VkImage> images(count); Check(vkGetSwapchainImagesKHR(device, swap, &count, images.data())); std::vector<bool> initialized(count, false);
    VkCommandPoolCreateInfo poolInfo = {}; poolInfo.sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO; poolInfo.queueFamilyIndex = family; poolInfo.flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT;
    VkCommandPool pool; Check(vkCreateCommandPool(device, &poolInfo, nullptr, &pool));
    VkCommandBufferAllocateInfo allocation = {}; allocation.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO; allocation.commandPool = pool; allocation.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY; allocation.commandBufferCount = 1;
    VkCommandBuffer command; Check(vkAllocateCommandBuffers(device, &allocation, &command));
    VkSemaphoreCreateInfo semaphoreInfo = {}; semaphoreInfo.sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO;
    VkSemaphore acquired, rendered; Check(vkCreateSemaphore(device, &semaphoreInfo, nullptr, &acquired)); Check(vkCreateSemaphore(device, &semaphoreInfo, nullptr, &rendered));
    LARGE_INTEGER frequency, previous, now; QueryPerformanceFrequency(&frequency); QueryPerformanceCounter(&previous);
    auto acquireExclusive = reinterpret_cast<PFN_vkAcquireFullScreenExclusiveModeEXT>(
        vkGetDeviceProcAddr(device, "vkAcquireFullScreenExclusiveModeEXT"));
    auto releaseExclusive = reinterpret_cast<PFN_vkReleaseFullScreenExclusiveModeEXT>(
        vkGetDeviceProcAddr(device, "vkReleaseFullScreenExclusiveModeEXT"));
    bool ownsExclusive = false, presentedExclusive = false, presentedSinceAcquire = false, quit = false;
    int exitCode = 0;
    if (exclusive && (!acquireExclusive || !releaseExclusive)) {
        exitCode = ExclusiveUnavailable("driver does not expose the acquire and release commands");
        quit = true;
    }
    if (mode == WindowMode::Borderless) {
        std::puts("PRESENTATION api=Vulkan mode=borderless");
        std::fflush(stdout);
    }
    auto end = GetTickCount64() + durationMs, report = GetTickCount64() + 1000; std::vector<double> samples;
    while (!quit && GetTickCount64() < end) {
        MSG message;
        while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) {
            if (message.message == WM_QUIT) { quit = true; break; }
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
        if (quit) break;
        if (exclusive) {
            if (GetForegroundWindow() != window) {
                if (ownsExclusive) {
                    VkResult releaseResult = releaseExclusive(device, swap);
                    if (releaseResult != VK_SUCCESS && releaseResult != VK_ERROR_FULL_SCREEN_EXCLUSIVE_MODE_LOST_EXT)
                        Check(releaseResult);
                    ownsExclusive = false;
                    std::puts("PRESENTATION api=Vulkan mode=exclusive state=released");
                    std::fflush(stdout);
                }
                Sleep(10);
                QueryPerformanceCounter(&previous);
                continue;
            }
            if (!ownsExclusive) {
                VkResult result = acquireExclusive(device, swap);
                if (result != VK_SUCCESS) {
                    std::fprintf(stderr, "PRESENTATION api=Vulkan mode=exclusive state=acquire-failed result=%d\n", result);
                    exitCode = 5;
                    break;
                }
                ownsExclusive = true;
                presentedSinceAcquire = false;
                std::puts("PRESENTATION api=Vulkan mode=exclusive state=acquired");
                std::fflush(stdout);
            }
        }
        uint32_t index;
        VkResult acquireResult = vkAcquireNextImageKHR(device, swap, fullscreen ? 100000000 : UINT64_MAX, acquired, VK_NULL_HANDLE, &index);
        if (fullscreen && acquireResult == VK_TIMEOUT) continue;
        if (exclusive && acquireResult == VK_ERROR_FULL_SCREEN_EXCLUSIVE_MODE_LOST_EXT) {
            ownsExclusive = false;
            std::puts("PRESENTATION api=Vulkan mode=exclusive state=lost");
            std::fflush(stdout);
            continue;
        }
        Check(acquireResult);
        Check(vkResetCommandBuffer(command, 0)); VkCommandBufferBeginInfo begin = {}; begin.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO; Check(vkBeginCommandBuffer(command, &begin));
        if (!initialized[index]) {
            VkImageMemoryBarrier barrier = {}; barrier.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER; barrier.oldLayout = VK_IMAGE_LAYOUT_UNDEFINED; barrier.newLayout = VK_IMAGE_LAYOUT_PRESENT_SRC_KHR; barrier.srcQueueFamilyIndex = barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED; barrier.image = images[index]; barrier.subresourceRange = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 };
            if (fullscreen) {
                barrier.newLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
                barrier.dstAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
                vkCmdPipelineBarrier(command, VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT, VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, nullptr, 0, nullptr, 1, &barrier);
                VkClearColorValue color = { {0.016f, 0.13f, 0.26f, 1.f} };
                vkCmdClearColorImage(command, images[index], VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, &color, 1, &barrier.subresourceRange);
                barrier.oldLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
                barrier.newLayout = VK_IMAGE_LAYOUT_PRESENT_SRC_KHR;
                barrier.srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
                barrier.dstAccessMask = 0;
            }
            vkCmdPipelineBarrier(command, fullscreen ? VK_PIPELINE_STAGE_TRANSFER_BIT : VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT,
                VK_PIPELINE_STAGE_BOTTOM_OF_PIPE_BIT, 0, 0, nullptr, 0, nullptr, 1, &barrier);
            initialized[index] = true;
        }
        Check(vkEndCommandBuffer(command)); VkPipelineStageFlags wait = VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT;
        VkSubmitInfo submit = {}; submit.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO; submit.waitSemaphoreCount = 1; submit.pWaitSemaphores = &acquired; submit.pWaitDstStageMask = &wait; submit.commandBufferCount = 1; submit.pCommandBuffers = &command; submit.signalSemaphoreCount = 1; submit.pSignalSemaphores = &rendered;
        Check(vkQueueSubmit(queue, 1, &submit, VK_NULL_HANDLE));
        VkPresentInfoKHR present = {}; present.sType = VK_STRUCTURE_TYPE_PRESENT_INFO_KHR; present.waitSemaphoreCount = 1; present.pWaitSemaphores = &rendered; present.swapchainCount = 1; present.pSwapchains = &swap; present.pImageIndices = &index;
        VkResult presentResult = vkQueuePresentKHR(queue, &present);
        Check(vkQueueWaitIdle(queue));
        if (exclusive && presentResult == VK_ERROR_FULL_SCREEN_EXCLUSIVE_MODE_LOST_EXT) {
            ownsExclusive = false;
            std::puts("PRESENTATION api=Vulkan mode=exclusive state=lost");
            std::fflush(stdout);
            continue;
        }
        Check(presentResult);
        presentedExclusive |= ownsExclusive;
        if (ownsExclusive && !presentedSinceAcquire) {
            std::puts("PRESENTATION api=Vulkan mode=exclusive state=presented");
            std::fflush(stdout);
            presentedSinceAcquire = true;
        }
        QueryPerformanceCounter(&now); samples.push_back(1000.0 * (now.QuadPart - previous.QuadPart) / frequency.QuadPart); previous = now;
        if (GetTickCount64() >= report) {
            auto sorted = samples; std::sort(sorted.begin(), sorted.end());
            std::printf("frames=%zu mean_ms=%.3f p95_ms=%.3f p99_ms=%.3f api=Vulkan\n", samples.size(), std::accumulate(samples.begin(), samples.end(), 0.0) / samples.size(), sorted[(sorted.size()-1)*95/100], sorted[(sorted.size()-1)*99/100]); std::fflush(stdout); samples.clear(); report = GetTickCount64() + 1000;
        }
    }
    Check(vkDeviceWaitIdle(device));
    if (ownsExclusive) releaseExclusive(device, swap);
    vkDestroySemaphore(device, acquired, nullptr); vkDestroySemaphore(device, rendered, nullptr); vkDestroyCommandPool(device, pool, nullptr); vkDestroySwapchainKHR(device, swap, nullptr); vkDestroyDevice(device, nullptr); vkDestroySurfaceKHR(instance, surface, nullptr); vkDestroyInstance(instance, nullptr); DestroyWindow(window);
    if (exclusive && exitCode == 0 && !presentedExclusive) return ExclusiveUnavailable("no frames presented in exclusive mode");
    return exitCode;
}
