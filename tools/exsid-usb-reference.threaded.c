// SPDX-License-Identifier: GPL-2.0-only
// Compile the very same driver and stimuli in threaded mode as a second unit.
#define EXSID_THREADED 1
#define HAVE_PTHREAD_H 1
#include "exsid-usb-reference.c"
