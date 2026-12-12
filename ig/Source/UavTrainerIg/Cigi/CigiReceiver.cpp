#include "Cigi/CigiReceiver.h"

#include "Common/UdpSocketBuilder.h"
#include "SocketSubsystem.h"
#include "Sockets.h"

DEFINE_LOG_CATEGORY_STATIC(LogCigi, Log, All);

FCigiReceiver::~FCigiReceiver()
{
	if (Socket)
	{
		Socket->Close();
		ISocketSubsystem::Get(PLATFORM_SOCKETSUBSYSTEM)->DestroySocket(Socket);
	}
}

bool FCigiReceiver::Open(int32 Port)
{
	Buffer.SetNumUninitialized(65536); // the largest UDP datagram
	// Not "reusable", so that a port already in use is an error instead of silence.
	Socket = FUdpSocketBuilder(TEXT("CIGI")).AsNonBlocking().BoundToPort(Port).WithReceiveBufferSize(256 * 1024).Build();
	if (Socket) UE_LOG(LogCigi, Display, TEXT("Listening for CIGI on UDP %d"), Port);
	else UE_LOG(LogCigi, Error, TEXT("Cannot listen for CIGI on UDP %d. Is another IG running?"), Port);
	return Socket != nullptr;
}

bool FCigiReceiver::ReceiveNewest(Cigi::Message& Out)
{
	if (!Socket) return false;

	bool bNewer = false;
	uint32 PendingSize = 0;
	while (Socket->HasPendingData(PendingSize))
	{
		int32 Size = 0;
		if (!Socket->Recv(Buffer.GetData(), Buffer.Num(), Size)) break;

		Cigi::Message Message;
		if (const char* Error = Cigi::Decode(Buffer.GetData(), static_cast<size_t>(Size), Message))
		{
			// Once is enough: a host of the wrong version would send 20 of these a second.
			if (!bWarnedAboutBadMessage) UE_LOG(LogCigi, Warning, TEXT("Ignoring a CIGI message: %s"), ANSI_TO_TCHAR(Error));
			bWarnedAboutBadMessage = true;
			continue;
		}
		if (!Gate.Accept(Message.Frame)) continue;
		Out = MoveTemp(Message);
		bNewer = true;
	}
	return bNewer;
}
