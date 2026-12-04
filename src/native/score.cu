// Scores every (strategy, row) pair at once: score = dot(weights of the strategy, features of the row).
// One GPU thread per pair. nst calls nst_score through P/Invoke; the return value is the CUDA error code, 0 on success.
#include <cuda_runtime.h>

__global__ void score(const float* features, int rows, int width, const float* weights, int strategies, float* scores)
{
    int i = blockIdx.x * blockDim.x + threadIdx.x;
    if (i >= rows * strategies) return;
    const float* w = weights + (i / rows) * width;
    const float* f = features + (i % rows) * width;
    float sum = 0.0f;
    for (int k = 0; k < width; k++) sum += w[k] * f[k];
    scores[i] = sum;
}

#ifdef _WIN32
#define NST_EXPORT extern "C" __declspec(dllexport)
#else
#define NST_EXPORT extern "C" __attribute__((visibility("default")))
#endif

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
