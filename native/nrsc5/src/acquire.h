#pragma once

#include <complex.h>
#include <fftw3.h>
#include "firdecim_cf32.h"

#define ONESIDED_TAPS 31

typedef struct
{
    struct input_t *input;
    firdecim_cf32 filter_fm;
    firdecim_cf32 filter_am;
    // One-sided versions of filter_fm, used while only one sideband is enabled so that the
    // disabled one cannot steer coarse acquisition. Index 0 keeps the NRSC-5 lower sideband
    // (positive input frequencies, before the FM conjugate), index 1 the upper. Taps are
    // stored reversed, history twice over so the newest 31 samples are always contiguous.
    float complex onesided_taps[2][ONESIDED_TAPS];
    float complex onesided_hist[2 * ONESIDED_TAPS];
    int onesided_pos;
    float complex in_buffer[FFTCP_FM * (ACQUIRE_SYMBOLS + 1)];
    float complex buffer[FFTCP_FM * (ACQUIRE_SYMBOLS + 1)];
    float complex sums[FFTCP_FM];
    float complex *fftin;
    float complex *fftout;
    float *shape;
    float shape_fm[FFTCP_FM];
    float shape_am[FFTCP_AM];
    fftwf_plan fft_plan_fm;
    fftwf_plan fft_plan_am;

    unsigned int idx;
    float prev_angle;
    float complex phase;
    int keep_extra;
    int cfo;

    int mode;
    int fft;
    int fftcp;
    int cp;
} acquire_t;

void acquire_process(acquire_t *st);
void acquire_keep_extra(acquire_t *st, int extra);
void acquire_cfo_adjust(acquire_t *st, int cfo);
unsigned int acquire_push(acquire_t *st, const float complex *buf, unsigned int length);
void acquire_reset(acquire_t *st);
void acquire_init(acquire_t *st, struct input_t *input);
void acquire_set_mode(acquire_t *st, int mode);
void acquire_free(acquire_t *st);
