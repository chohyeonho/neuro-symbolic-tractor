// Scores every (strategy, row) pair at once: score = dot(weights of the strategy, features of the row).
// One GPU thread per pair. nst reaches these two functions through P/Invoke; each returns a CUDA error code as described.
#include <cuda_runtime.h>

__global__ void score(const float* features, int rows, int width, const float* weights, int strategies, float* scores)
{
    int i = blockIdx.x * blockDim.x + threadIdx.x;
    if (i >= rows * strategies) return;
    const float* w = weights + (i / rows) * width;
    const float* f = features + (i % rows) * width;
    float sum = 0.0f;
    // Each product is rounded before it is added, as on the CPU: a fused multiply-add, which nvcc makes of sum += w * f by
    // default, keeps the product exact and can leave a score just above zero where the CPU's is zero.
    for (int k = 0; k < width; k++) sum = __fadd_rn(sum, __fmul_rn(w[k], f[k]));
    scores[i] = sum;
}

#define NST_EXPORT extern "C" __declspec(dllexport)

// The number of GPUs CUDA can use, or minus the CUDA error code when it cannot ask, as on a machine with no NVIDIA driver.
NST_EXPORT int nst_devices()
{
    int count = 0;
    cudaError_t e = cudaGetDeviceCount(&count);
    return e == cudaSuccess ? count : -(int)e;
}

// Fills scores[s * rows + r]; returns the CUDA error code, 0 on success.
NST_EXPORT int nst_score(const float* features, int rows, int width, const float* weights, int strategies, float* scores)
{
    float *f = nullptr, *w = nullptr, *s = nullptr;
    size_t fb = sizeof(float) * rows * width, wb = sizeof(float) * strategies * width, sb = sizeof(float) * rows * strategies;
    cudaError_t e = cudaMalloc(&f, fb);
    if (e == cudaSuccess) e = cudaMalloc(&w, wb);
    if (e == cudaSuccess) e = cudaMalloc(&s, sb);
    if (e == cudaSuccess) e = cudaMemcpy(f, features, fb, cudaMemcpyHostToDevice);
    if (e == cudaSuccess) e = cudaMemcpy(w, weights, wb, cudaMemcpyHostToDevice);
    if (e == cudaSuccess)
    {
        int threads = 256, blocks = (rows * strategies + threads - 1) / threads;
        score<<<blocks, threads>>>(f, rows, width, w, strategies, s);
        e = cudaGetLastError();
    }
    if (e == cudaSuccess) e = cudaMemcpy(scores, s, sb, cudaMemcpyDeviceToHost);
    cudaFree(f);
    cudaFree(w);
    cudaFree(s);
    return (int)e;
}
