// SPDX-License-Identifier: AGPL-3.0-only
//
// chiaki-stale-av-packet.patch'in sınaması (GitHub #1862): sahte konsol, yerel UDP üzerinden libchiaki'nin GERÇEK
// takion.c'sine (el sıkışma, GMAC, sıralama kuyruğu) ve videoreceiver.c'sine şifreli kareler gönderir; araya çok eski,
// kendi anahtar konumuyla geçerli bir paket sokar ve sonrasında kaç karenin görüntü geri çağrısına ulaştığını sayar.
// Çalıştırma: tools/chiaki-sim/stale.sh (yamasız ve yamalı ağaçla iki kez derler).
//
// Gerçek olanlar: takion.c, takionsendbuffer.c, reorderqueue.c, gkcrypt.c, videoreceiver.c, frameprocessor.c, iş
// parçacıkları, saat ve soket. Benzetilenler: konsol, FEC (hep başarısız: her birim gönderilir, gerekmez), dilim başlığı.
// Kareler gerçek zamandan hızlı gider: donma dizinlere bağlı olduğu için kare sayısıyla ölçülür (30 kare = 1 sn).

#include <chiaki/feedback.h>
#include <chiaki/fec.h>
#include <chiaki/gkcrypt.h>
#include <chiaki/session.h>
#include <chiaki/takion.h>
#include <chiaki/videoreceiver.h>

#include <arpa/inet.h>
#include <netinet/in.h>
#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/time.h>
#include <unistd.h>

// --- libchiaki'nin sınamada gerekmeyen parçaları ---

const char *chiaki_error_string(ChiakiErrorCode code) { (void)code; return "error"; }
void *chiaki_aligned_alloc(size_t alignment, size_t size) { void *r = NULL; return posix_memalign(&r, alignment, size) ? NULL : r; }
void chiaki_aligned_free(void *ptr) { free(ptr); }
ChiakiErrorCode chiaki_fec_decode(uint8_t *frame_buf, size_t unit_size, size_t stride, unsigned int k, unsigned int m, const unsigned int *erasures, size_t erasures_count)
{
	(void)frame_buf; (void)unit_size; (void)stride; (void)k; (void)m; (void)erasures; (void)erasures_count;
	return CHIAKI_ERR_FEC_FAILED;
}
void chiaki_session_send_event(ChiakiSession *session, ChiakiEvent *event) { (void)session; (void)event; }

static atomic_bool idr_wanted;
ChiakiErrorCode stream_connection_send_idr_request(ChiakiStreamConnection *sc) { (void)sc; idr_wanted = true; return CHIAKI_ERR_SUCCESS; }
ChiakiErrorCode stream_connection_send_corrupt_frame(ChiakiStreamConnection *sc, ChiakiSeqNum16 start, ChiakiSeqNum16 end) { (void)sc; (void)start; (void)end; return CHIAKI_ERR_SUCCESS; }

#define KIND_P 0
#define KIND_IDR 1
void chiaki_bitstream_init(ChiakiBitstream *b, ChiakiLog *log, ChiakiCodec codec) { (void)b; (void)log; (void)codec; }
bool chiaki_bitstream_header(ChiakiBitstream *b, uint8_t *data, unsigned size) { (void)b; (void)data; (void)size; return true; }
bool chiaki_bitstream_slice(ChiakiBitstream *b, uint8_t *data, unsigned size, ChiakiBitstreamSlice *slice)
{
	(void)b; (void)size;
	slice->slice_type = data[0] == KIND_IDR ? CHIAKI_BITSTREAM_SLICE_I : CHIAKI_BITSTREAM_SLICE_P;
	slice->reference_frame = 0;
	return true;
}
bool chiaki_bitstream_slice_set_reference_frame(ChiakiBitstream *b, uint8_t *data, unsigned size, unsigned ref) { (void)b; (void)data; (void)size; (void)ref; return false; }

// --- günlük ---

static int verbose;
static atomic_int log_stale, log_old_frame, log_mac;
static void log_cb(ChiakiLogLevel level, const char *msg, void *user)
{
	(void)user;
	if(strstr(msg, "ignored a stale")) log_stale++;
	if(strstr(msg, "old frame packet")) log_old_frame++;
	if(strstr(msg, "MAC mismatch")) log_mac++;
	if(verbose && level != CHIAKI_LOG_VERBOSE)
		printf("      [%c] %s\n", chiaki_log_level_char(level), msg);
}

// --- istemci (uygulamanın yerinde) ---

static ChiakiLog client_log;
static ChiakiTakion takion;
static ChiakiSession *session;
static ChiakiVideoReceiver *receiver;
static ChiakiGKCrypt *client_crypt;
static bool crypt_late; // şifreleme el sıkışmayla değil, konsolun denetim iletisiyle kurulur (ertelenen paketler)
static atomic_int connected, control_seen, audio_seen, delivered;

static bool video_cb(uint8_t *buf, size_t size, int32_t lost, bool recovered, void *user)
{
	(void)buf; (void)lost; (void)recovered; (void)user;
	if(size > 4) // profil başlığı kare değildir
		delivered++;
	return true;
}

static void takion_cb(ChiakiTakionEvent *event, void *user)
{
	(void)user;
	switch(event->type)
	{
		case CHIAKI_TAKION_EVENT_TYPE_CONNECTED:
			if(!crypt_late)
				chiaki_takion_set_crypt(&takion, NULL, client_crypt);
			connected = 1;
			break;
		case CHIAKI_TAKION_EVENT_TYPE_DATA:
			if(crypt_late && !takion.gkcrypt_remote)
				chiaki_takion_set_crypt(&takion, NULL, client_crypt);
			control_seen++;
			break;
		case CHIAKI_TAKION_EVENT_TYPE_AV: // streamconnection.c: stream_connection_takion_av
			chiaki_gkcrypt_decrypt(client_crypt, event->av->key_pos + CHIAKI_GKCRYPT_BLOCK_SIZE, event->av->data, event->av->data_size);
			if(event->av->is_video)
				chiaki_video_receiver_av_packet(receiver, event->av);
			else
				audio_seen++;
			break;
		default:
			break;
	}
}

// --- konsol ---

#define UNITS_SOURCE 12
#define UNITS_FEC 1
#define UNITS (UNITS_SOURCE + UNITS_FEC)
#define UNIT_SIZE 1400
#define TAG_CONSOLE 0x51234567

typedef struct { uint8_t buf[1500]; size_t size; } Packet;

static ChiakiGKCrypt *console_crypt;
static int console_sock;
static uint32_t client_tag, control_seq;
static uint64_t key_pos;
static uint16_t packet_index, frame_index, audio_index;
static int audio_sent;
static uint8_t version;

static void put16(uint8_t *p, uint16_t v) { v = htons(v); memcpy(p, &v, 2); }
static void put32(uint8_t *p, uint32_t v) { v = htonl(v); memcpy(p, &v, 4); }
static void die(const char *what) { printf("HATA: %s\n", what); exit(1); }

static uint64_t advance(size_t size)
{
	uint64_t r = key_pos;
	key_pos += 0x10 + (size + 0xf) / 0x10 * 0x10;
	return r;
}

static Packet av_packet(bool video, uint64_t pos, uint16_t index, uint16_t frame, uint16_t unit, uint8_t kind, size_t data_size)
{
	Packet p = { 0 };
	uint8_t *b = p.buf;
	b[0] = video ? 2 : 3;
	put16(b + 1, index);
	put16(b + 3, frame);
	put32(b + 5, video ? ((uint32_t)unit << 0x15 | (UNITS - 1) << 0xa | UNITS_FEC) : (uint32_t)unit << 0x18);
	put32(b + 0xe, (uint32_t)pos);
	size_t header = video ? 0x15 : (version == 12 ? 0x14 : 0x13); // PS5'in ses paketinde bir bayt fazla
	uint8_t *data = b + header;
	memset(data, 0x5a, data_size);
	if(video)
	{
		put16(data, 0); // birimin dolgu boyu
		data[2] = kind;
	}
	p.size = header + data_size;
	chiaki_gkcrypt_encrypt(console_crypt, pos + CHIAKI_GKCRYPT_BLOCK_SIZE, data, data_size);
	if(chiaki_takion_packet_mac(console_crypt, b, p.size, pos, NULL, NULL) != CHIAKI_ERR_SUCCESS)
		die("konsol GMAC hesaplayamadi");
	return p;
}

static void send_packet(const Packet *p)
{
	while(send(console_sock, p->buf, p->size, 0) < 0)
		usleep(100);
}

static void wait_for(atomic_int *counter, int value, const char *what)
{
	for(int i = 0; i < 50000 && *counter < value; i++)
		usleep(100);
	if(*counter < value)
		die(what);
}

// Ses paketi sıralama kuyruğuna girmez, geri çağrıya sırayla ulaşır: buraya kadar gönderilen her paket işlendi demektir.
static void sync_with_client(void)
{
	Packet p = av_packet(false, advance(100), audio_index, audio_index, 0, 0, 100);
	audio_index++;
	send_packet(&p);
	wait_for(&audio_seen, ++audio_sent, "ses paketi istemciye ulasmadi");
}

static void next_frame(Packet out[UNITS])
{
	uint8_t kind = atomic_exchange(&idr_wanted, false) ? KIND_IDR : KIND_P;
	for(int u = 0; u < UNITS; u++)
		out[u] = av_packet(true, advance(UNIT_SIZE), packet_index++, frame_index, (uint16_t)u, kind, UNIT_SIZE);
	frame_index++;
}

static void send_frames(int count)
{
	Packet f[UNITS];
	for(int i = 0; i < count; i++)
	{
		next_frame(f);
		for(int u = 0; u < UNITS; u++)
			send_packet(&f[u]);
		sync_with_client();
	}
}

static void send_control(uint64_t pos)
{
	Packet p = { 0 };
	uint8_t *b = p.buf;
	const size_t payload = 9 + 4;
	put32(b + 1, client_tag);
	put32(b + 9, (uint32_t)pos);
	b[0xe] = 1; // chunk_flags
	put16(b + 0xf, (uint16_t)(payload + 4));
	put32(b + 0x11, control_seq++);
	p.size = 0x11 + payload;
	chiaki_takion_packet_mac(console_crypt, b, p.size, pos, NULL, NULL);
	send_packet(&p);
}

static void handshake(void)
{
	uint8_t b[256];
	struct sockaddr_in from;
	socklen_t from_len = sizeof(from);
	if(recvfrom(console_sock, b, sizeof(b), 0, (struct sockaddr *)&from, &from_len) != 0x21)
		die("INIT gelmedi");
	connect(console_sock, (struct sockaddr *)&from, from_len);
	memcpy(&client_tag, b + 0x11, 4);
	client_tag = ntohl(client_tag);
	memset(b, 0, sizeof(b));
	put32(b + 1, client_tag);
	b[0xd] = 2; // INIT_ACK
	put16(b + 0xf, 0x10 + 0x20 + 4);
	put32(b + 0x11, TAG_CONSOLE);
	put32(b + 0x15, 0x19000);
	put16(b + 0x19, 0x64);
	put16(b + 0x1b, 0x64);
	control_seq = TAG_CONSOLE;
	send(console_sock, b, 0x11 + 0x30, 0);
	if(recv(console_sock, b, sizeof(b), 0) != 0x31 || b[0xd] != 0xa)
		die("COOKIE gelmedi");
	memset(b, 0, sizeof(b));
	put32(b + 1, client_tag);
	b[0xd] = 0xb; // COOKIE_ACK
	put16(b + 0xf, 4);
	send(console_sock, b, 0x11, 0);
	wait_for(&connected, 1, "istemci baglanmadi");
}

// Oturumun ortasından başlar: sayaçlar verilen değerlerden sürer (libchiaki ilk paketteki değerleri alır).
static void start(uint8_t protocol, uint64_t first_key_pos, uint16_t first_packet, uint16_t first_frame, bool late_crypt)
{
	version = protocol;
	key_pos = first_key_pos;
	packet_index = first_packet;
	frame_index = first_frame;
	audio_index = 100;
	crypt_late = late_crypt;
	audio_sent = 0;
	connected = control_seen = audio_seen = delivered = log_stale = log_old_frame = log_mac = 0;
	idr_wanted = true; // akış bir IDR karesiyle başlar

	chiaki_log_init(&client_log, CHIAKI_LOG_ALL & ~CHIAKI_LOG_VERBOSE, log_cb, NULL);
	static uint8_t handshake_key[CHIAKI_HANDSHAKE_KEY_SIZE] = { 1, 2, 3 }, secret[CHIAKI_ECDH_SECRET_SIZE] = { 4, 5, 6 };
	static ChiakiLog quiet;
	console_crypt = chiaki_gkcrypt_new(&quiet, 0, 3, handshake_key, secret);
	client_crypt = chiaki_gkcrypt_new(&client_log, CHIAKI_GKCRYPT_KEY_BUF_BLOCKS_DEFAULT, 3, handshake_key, secret);

	session = calloc(1, sizeof(*session));
	session->log = &client_log;
	session->connect_info.enable_idr_on_fec_failure = true;
	session->video_sample_cb = video_cb;
	receiver = chiaki_video_receiver_new(session, NULL);
	ChiakiVideoProfile profile = { .width = 1920, .height = 1080, .header = calloc(1, 4), .header_sz = 4 };
	chiaki_video_receiver_stream_info(receiver, &profile, 1);

	console_sock = socket(AF_INET, SOCK_DGRAM, 0);
	struct sockaddr_in addr = { .sin_family = AF_INET, .sin_addr.s_addr = htonl(INADDR_LOOPBACK) };
	bind(console_sock, (struct sockaddr *)&addr, sizeof(addr));
	socklen_t len = sizeof(addr);
	getsockname(console_sock, (struct sockaddr *)&addr, &len);
	struct timeval tv = { .tv_sec = 5 };
	setsockopt(console_sock, SOL_SOCKET, SO_RCVTIMEO, &tv, sizeof(tv));

	memset(&takion, 0, sizeof(takion)); // oturumda olduğu gibi (chiaki_session_init)
	takion.key_state.prev = first_key_pos; // konumun üst 32 biti pakette yok; oturumun o ana kadarki hâli
	ChiakiTakionConnectInfo info = { .log = &client_log, .sa = (struct sockaddr *)&addr, .sa_len = sizeof(addr), .cb = takion_cb,
		.enable_crypt = true, .protocol_version = protocol, .close_socket = true };
	if(chiaki_takion_connect(&takion, &info, NULL) != CHIAKI_ERR_SUCCESS)
		die("chiaki_takion_connect");
	handshake();
}

static void stop(void)
{
	chiaki_takion_close(&takion);
	close(console_sock);
	chiaki_video_receiver_free(receiver);
	chiaki_gkcrypt_free(client_crypt);
	chiaki_gkcrypt_free(console_crypt);
	free(session);
}

// --- senaryolar ---

static int failures;

// expected: araya girenden SONRA görüntüye ulaşması gereken kare (-1: yalnız yamalı ağaçta denetlenir, hepsi).
static void result(const char *name, int sent, int got, int expected, int lines, int lines_max)
{
#ifndef PATCHED
	if(expected < 0)
		expected = got; // yamasız ağaçta yalnız gösterilir
	lines_max = lines;
#else
	if(expected < 0)
		expected = sent;
#endif
	bool ok = got == expected && lines <= lines_max;
	printf("  %-58s %4d/%-4d kare", name, got, sent);
	if(got < sent)
		printf("  (%.1f sn goruntu yok)", (sent - got) / 30.0);
	printf("  eski paket satiri %d, eski kare satiri %d%s\n", lines, (int)log_old_frame, ok ? "" : "   <-- HATA");
	if(!ok)
		failures++;
}

// Kare ortasında (5 birimden sonra) eski bir video paketi gelir, akış kesintisiz sürer.
static void old_packet(const char *name, uint8_t protocol, uint64_t now_pos, uint64_t old_pos, uint16_t old_packet_ahead, uint16_t old_frame_ahead, int old_count, int expected)
{
	start(protocol, now_pos, 41000, 57480, false);
	send_frames(100);
	if(delivered != 100)
		die("temiz agda her kare ulasmali");
	Packet f[UNITS];
	next_frame(f);
	for(int u = 0; u < UNITS; u++)
	{
		if(u == 5)
			for(int i = 0; i < old_count; i++)
			{
				Packet old = av_packet(true, old_pos + (uint64_t)i * 0x600, (uint16_t)(packet_index + old_packet_ahead + i),
					(uint16_t)(frame_index + old_frame_ahead), (uint16_t)(3 + i % 5), KIND_P, UNIT_SIZE);
				send_packet(&old);
				if(i % 50 == 49)
					sync_with_client();
			}
		send_packet(&f[u]);
	}
	sync_with_client();
	send_frames(449); // 450 kare = 15 sn: uygulamanın görüntü bekçisi oturumu bu kadar sonra yeniden kuruyor
	result(name, 450, delivered - 100, expected, log_stale, 1);
	stop();
}

int main(int argc, char **argv)
{
	verbose = argc > 1 && !strcmp(argv[1], "-v");
	setvbuf(stdout, NULL, _IOLBF, 0);

	// Günlükteki olay: 1924. saniye, anahtar konumu 0x7bca4ad0 iken 0x209872f0'lı paket (1,5 GB, ~1400 sn eski).
	old_packet("PS5, #1862'deki paket (1,5 GB eski)", 12, 0x7bb00000, 0x209872f0, 3300, 23536, 1, -1);
	old_packet("PS5, ayni, kare dizini geride (oturum < 1092 sn)", 12, 0x7bb00000, 0x209872f0, 3300, 45000, 1, -1);
	old_packet("PS4 (v9), ayni paket", 9, 0x7bb00000, 0x209872f0, 3300, 23536, 1, -1);
	old_packet("anahtar konumu 4 GB'i asarken, 1,3 GB eski paket", 12, 0xffd00000, 0xb0000000, 3300, 23536, 1, -1);
	old_packet("4 GB'i astiktan sonra (6 GB), 1,5 GB eski paket", 12, 0x17bb00000, 0x1209872f0, 3300, 23536, 1, -1);
	old_packet("arka arkaya 500 eski paket: tek satir", 12, 0x7bb00000, 0x209872f0, 3300, 23536, 500, -1);
	// 2 GB'tan eski: 32 bitlik konum ileriye çözülür, GMAC tutmaz, paket eskisi gibi orada düşer.
	old_packet("2,5 GB eski paket (GMAC'te duser)", 12, 0xc0000000, 0x20000000, 3300, 23536, 1, 450);
	// Payın içindeki (0,9 MB) eski paketi sıralama kuyruğu dizininden tanır.
	old_packet("0,9 MB eski paket (kuyruk duser)", 12, 0x7bb00000, 0x7bb00000 + 100 * (UNITS * 0x590 + 0x80) - 0xe6000, (uint16_t)-660, (uint16_t)-51, 1, 450);

	// Sırası az bozulan paketler (ağda olağan) eskisi gibi yerine konur.
	start(12, 0x7bb00000, 41000, 57480, false);
	for(int i = 0; i < 225; i++)
	{
		Packet a[UNITS], b[UNITS];
		next_frame(a);
		next_frame(b);
		for(int u = 0; u < UNITS; u++)
			if(u != 4)
				send_packet(&a[u]);
		for(int u = 0; u < UNITS; u++)
		{
			send_packet(&b[u]);
			if(u == 6)
				send_packet(&a[4]); // 15 paket geç
		}
		sync_with_client();
	}
	result("sirasi bozulan paketler (15 paket gec)", 450, delivered, 450, log_stale, 0);
	stop();

	// Ses öne geçerse (Wi-Fi'da ses önceliği) arkasında bekleyen 3 MB'lık video eski sayılmaz.
	start(12, 0x7bb00000, 41000, 57480, false);
	send_frames(100);
	{
		enum { BACKLOG = 160 };
		static Packet f[BACKLOG][UNITS];
		uint64_t before = key_pos;
		for(int i = 0; i < BACKLOG; i++)
			next_frame(f[i]);
		if(key_pos - before < 2 * 0x100000)
			die("birikme paydan kucuk");
		sync_with_client(); // ses önce varır
		for(int i = 0; i < BACKLOG; i++)
		{
			for(int u = 0; u < UNITS; u++)
				send_packet(&f[i][u]);
			usleep(300);
		}
	}
	send_frames(290);
	result("ses 3 MB one gecer, video arkadan gelir", 450, delivered - 100, 450, log_stale, 0);
	// Denetim paketi eski anahtar konumuyla yeniden gönderilebilir: davranışı değişmedi.
	send_control(key_pos - 0x300000);
	send_control(advance(16));
	wait_for(&control_seen, 2, "eski konumlu denetim paketi islenmedi");
	send_frames(10);
	result("3 MB eski konumlu denetim paketi islenir", 10, delivered - 550, 10, log_stale, 0);
	stop();

	// Şifreleme kurulmadan gelen paketler ertelenir, kurulunca hepsi işlenir.
	start(12, 0, 1, 1, true);
	{
		Packet f[2][UNITS];
		next_frame(f[0]);
		next_frame(f[1]);
		for(int i = 0; i < 2; i++)
			for(int u = 0; u < UNITS; u++)
				send_packet(&f[i][u]);
		send_control(advance(16));
		wait_for(&control_seen, 1, "sifrelemeyi kuran denetim paketi gelmedi");
	}
	send_frames(448);
	result("sifreleme kurulmadan gelen (ertelenen) kareler", 450, delivered, 450, log_stale, 0);
	stop();

	if(failures)
		printf("%d senaryo HATALI\n", failures);
	return failures ? 1 : 0;
}
