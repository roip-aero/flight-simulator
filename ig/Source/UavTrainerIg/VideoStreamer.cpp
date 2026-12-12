#include "VideoStreamer.h"

#include "HAL/PlatformTime.h"
#include "HAL/RunnableThread.h"
#include "Misc/ScopeLock.h"

DEFINE_LOG_CATEGORY_STATIC(LogVideo, Log, All);

FVideoStreamer::FVideoStreamer(FString InFfmpegPath, FString InEncoderArgs, FString InUrl)
	: FfmpegPath(MoveTemp(InFfmpegPath)), EncoderArgs(MoveTemp(InEncoderArgs)), Url(MoveTemp(InUrl))
{
	Thread = FRunnableThread::Create(this, TEXT("IgVideo"));
}

FVideoStreamer::~FVideoStreamer()
{
	if (Thread)
	{
		Thread->Kill(true); // calls Stop and waits for Run to return
		delete Thread;
	}
}

void FVideoStreamer::Send(TArray<FColor>& Pixels, FIntPoint Size)
{
	if (Size.X <= 0 || Size.Y <= 0 || Pixels.Num() != Size.X * Size.Y) return;
	{
		FScopeLock Lock(&FrameLock);
		Swap(NextFrame, Pixels);
		NextSize = Size;
	}
	Wake->Trigger();
}

uint32 FVideoStreamer::Run()
{
	TArray<FColor> Frame;
	while (!bStopping)
	{
		Wake->Wait();
		FIntPoint Size;
		{
			FScopeLock Lock(&FrameLock);
			Size = NextSize;
			NextSize = FIntPoint::ZeroValue;
			Swap(Frame, NextFrame);
		}
		if (bStopping || Size == FIntPoint::ZeroValue) continue;

		if (EncoderInput && Size != EncoderSize) CloseEncoder(); // the window was resized
		if (!EncoderInput && !StartEncoder(Size)) continue;

		if (!FPlatformProcess::WritePipe(EncoderInput, reinterpret_cast<const uint8*>(Frame.GetData()),
		                                 Frame.Num() * static_cast<int32>(sizeof(FColor))))
		{
			if (!bStopping) UE_LOG(LogVideo, Error, TEXT("FFmpeg stopped. Trying again in 5 seconds. To see why, run the command above by hand."));
			CloseEncoder();
			RetryAt = FPlatformTime::Seconds() + 5;
		}
	}
	CloseEncoder();
	return 0;
}

void FVideoStreamer::Stop()
{
	bStopping = true;
	{
		// Run may be waiting for FFmpeg to take a frame; without FFmpeg that write fails at once.
		FScopeLock Lock(&EncoderLock);
		if (Encoder.IsValid()) FPlatformProcess::TerminateProc(Encoder);
	}
	Wake->Trigger();
}

bool FVideoStreamer::StartEncoder(FIntPoint Size)
{
	if (FPlatformTime::Seconds() < RetryAt) return false;

	// Frames are stamped with the time they arrive, so that the video keeps up when the IG renders slower than 30 fps:
	// "-framerate 1000" only makes those stamps precise to 1 ms, and "-r 30" repeats or drops frames to make 30.
	// QGC can join at any moment, so there is a keyframe twice a second, each with the stream's parameters (dump_extra).
	const FString Args = FString::Printf(
		TEXT("-hide_banner -loglevel error -probesize 32 -analyzeduration 0 -fflags nobuffer ")
		TEXT("-use_wallclock_as_timestamps 1 -f rawvideo -pixel_format bgr0 -video_size %dx%d -framerate 1000 -i pipe:0 ")
		TEXT("-vf scale=1280:720,format=yuv420p -r 30 -g 15 -bf 0 %s ")
		TEXT("-bsf:v dump_extra=freq=keyframe -flush_packets 1 -payload_type 96 -f rtp \"%s?pkt_size=1200\""),
		Size.X, Size.Y, *EncoderArgs, *Url);

	FScopeLock Lock(&EncoderLock);
	if (bStopping) return false;

	void* ChildInput = nullptr;
	if (!FPlatformProcess::CreatePipe(ChildInput, EncoderInput, true)) return false; // true: FFmpeg inherits only the reading end
	Encoder = FPlatformProcess::CreateProc(*FfmpegPath, *Args, false, true, true, nullptr, 0, nullptr, nullptr, ChildInput);
	// Our copy of the reading end has to go, or writing would not fail when FFmpeg ends.
	FPlatformProcess::ClosePipe(ChildInput, nullptr);

	if (!Encoder.IsValid())
	{
		FPlatformProcess::ClosePipe(nullptr, EncoderInput);
		EncoderInput = nullptr;
		RetryAt = FPlatformTime::Seconds() + 60;
		UE_LOG(LogVideo, Error, TEXT("Cannot start \"%s\", so QGC gets no video. Install FFmpeg or pass -FfmpegPath=<ffmpeg.exe>."), *FfmpegPath);
		return false;
	}
	EncoderSize = Size;
	UE_LOG(LogVideo, Display, TEXT("Streaming %dx%d to %s: \"%s\" %s"), Size.X, Size.Y, *Url, *FfmpegPath, *Args);
	return true;
}

void FVideoStreamer::CloseEncoder()
{
	FScopeLock Lock(&EncoderLock);
	if (EncoderInput) FPlatformProcess::ClosePipe(nullptr, EncoderInput); // FFmpeg ends when its input does
	EncoderInput = nullptr;
	if (Encoder.IsValid()) FPlatformProcess::CloseProc(Encoder);
	Encoder.Reset();
}
