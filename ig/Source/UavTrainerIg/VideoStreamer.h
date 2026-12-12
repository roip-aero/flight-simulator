#pragma once

#include "CoreMinimal.h"
#include "HAL/CriticalSection.h"
#include "HAL/Event.h"
#include "HAL/PlatformProcess.h"
#include "HAL/Runnable.h"

#include <atomic>

class FRunnableThread;

/**
 * Sends the picture to QGC as H.264 in RTP. FFmpeg does the encoding, as a separate process that gets raw frames on its
 * standard input. Writing a frame blocks until FFmpeg has taken it, so that happens on a thread of its own, and a frame
 * that is still waiting when the next one comes is dropped: late video is worse than missing video.
 */
class FVideoStreamer : public FRunnable
{
public:
	FVideoStreamer(FString InFfmpegPath, FString InEncoderArgs, FString InUrl);
	virtual ~FVideoStreamer() override;

	/** Game thread. Takes the pixels and leaves an old buffer in their place, to save allocating one per frame. */
	void Send(TArray<FColor>& Pixels, FIntPoint Size);

	virtual uint32 Run() override;
	/** Called by FRunnableThread::Kill. */
	virtual void Stop() override;

private:
	bool StartEncoder(FIntPoint Size);
	void CloseEncoder();

	const FString FfmpegPath, EncoderArgs, Url;
	FRunnableThread* Thread = nullptr;
	FEventRef Wake{EEventMode::AutoReset};
	std::atomic<bool> bStopping = false;

	FCriticalSection FrameLock;
	TArray<FColor> NextFrame;
	FIntPoint NextSize = FIntPoint::ZeroValue;

	// Changed by the streaming thread only; the lock is for Stop, which ends the process from outside.
	FCriticalSection EncoderLock;
	FProcHandle Encoder;
	void* EncoderInput = nullptr;
	FIntPoint EncoderSize = FIntPoint::ZeroValue;
	double RetryAt = 0;
};
