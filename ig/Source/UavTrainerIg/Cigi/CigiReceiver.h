#pragma once

#include "Cigi/CigiDecoder.h"
#include "CoreMinimal.h"

class FSocket;

/** Listens for the host's CIGI datagrams and keeps only the newest one. Game thread only. */
class FCigiReceiver
{
public:
	FCigiReceiver() = default;
	~FCigiReceiver();
	FCigiReceiver(const FCigiReceiver&) = delete;
	FCigiReceiver& operator=(const FCigiReceiver&) = delete;

	/** False if the port is taken, for example by a second IG on this PC. */
	bool Open(int32 Port);

	/** Reads everything that has arrived. True if Out now holds a newer message than last time. */
	bool ReceiveNewest(Cigi::Message& Out);

private:
	FSocket* Socket = nullptr;
	Cigi::FrameGate Gate;
	TArray<uint8> Buffer;
	bool bWarnedAboutBadMessage = false;
};
