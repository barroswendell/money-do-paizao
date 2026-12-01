import { useTheme } from '../theme/ThemeProvider';
import { useEffect, useState } from 'react';
import { ActivityIndicator, Modal, Platform, Pressable, ScrollView, View } from 'react-native';
import { randomUUID } from 'expo-crypto';
import { getDocumentAsync, type DocumentPickerAsset } from 'expo-document-picker';
import { File as LocalFile } from 'expo-file-system';
import { CheckCircle2, ChevronDown, ChevronUp, Download, HandCoins, History, Paperclip, Percent, X } from 'lucide-react-native';
import { NativeStackScreenProps } from '@react-navigation/native-stack';
import { RecordActions } from '../components/RecordActions';
import { useRecordEditor } from '../lib/use-record-editor';
import { Button, ButtonText } from '../components/ui/button';
import { Card } from '../components/ui/card';
import { FieldLabel, fieldControl, Input } from '../components/ui/input';
import { FormToggle, ScreenHeader } from '../components/ui/screen-header';
import { Text } from '../components/ui/text';
import { RootStackParamList } from '../navigation/AppNavigator';
import { saveLoan, downloadLoanPaymentReceipt, getCustomers, getLoans, registerLoanPayment, type Customer, type Loan, type LoanPayment, type LoanPaymentType } from '../services/api';
import { formatCurrency, formatDate, formatMoneyInput, parseMoneyCents } from '../lib/format';

type Props = NativeStackScreenProps<RootStackParamList, 'Loans'>;
type PendingPayment = { loan: Loan; type: LoanPaymentType; requestId: string };

const MAX_RECEIPT_BYTES = 5 * 1024 * 1024;
const RECEIPT_TYPES = ['application/pdf', 'image/jpeg', 'image/png'];

function parseNumber(value: string) {
  return Number(value.replace(',', '.').replace(/[^0-9.-]/g, ''));
}

function discardPickedReceipt(receipt: DocumentPickerAsset) {
  if (Platform.OS === 'web') {
    URL.revokeObjectURL(receipt.uri);
    return;
  }

  try {
    const file = new LocalFile(receipt.uri);
    if (file.exists) file.delete();
  } catch {
    // The document picker only copies the file into the system-managed cache.
  }
}

export function LoansScreen({ navigation, route }: Props) {
  const { colors } = useTheme();
  const { token } = route.params;
  const [loans, setLoans] = useState<Loan[]>([]);
  const [customers, setCustomers] = useState<Customer[]>([]);
  const [pickerOpen, setPickerOpen] = useState(false);
  const [selectedCustomer, setSelectedCustomer] = useState<Pick<Customer, 'id' | 'name'> | null>(null);
  const [principalAmount, setPrincipalAmount] = useState('');
  const [dueDay, setDueDay] = useState('');
  const [monthlyInterest, setMonthlyInterest] = useState('');
  const [lateDailyInterestAmount, setLateDailyInterestAmount] = useState('');
  const [notes, setNotes] = useState('');
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [expandedLoanId, setExpandedLoanId] = useState('');
  const [pendingPayment, setPendingPayment] = useState<PendingPayment | null>(null);
  const [receipt, setReceipt] = useState<DocumentPickerAsset | null>(null);
  const [pickingReceipt, setPickingReceipt] = useState(false);
  const [savingPayment, setSavingPayment] = useState(false);
  const [paymentError, setPaymentError] = useState('');
  const [downloadingPaymentId, setDownloadingPaymentId] = useState('');
  const [downloadError, setDownloadError] = useState<{ paymentId: string; message: string } | null>(null);
  const editor = useRecordEditor<Loan>((record) => {
    setSelectedCustomer(record ? { id: record.customerId, name: record.customerName } : null);
    setPrincipalAmount(record ? formatMoneyInput(record.principalAmount) : '');
    setDueDay(record ? String(record.dueDay) : '');
    setMonthlyInterest(record ? String(record.monthlyInterestRatePercent).replace('.', ',') : '');
    setLateDailyInterestAmount(record ? formatMoneyInput(record.lateDailyInterestAmount ?? 0) : '');
    setNotes(record?.notes ?? '');
    setPickerOpen(false);
    setError('');
  }, route.params.openCreate ?? false);
  const termsLocked = editor.record?.status === 'Paid' || !!editor.record?.payments?.length;
  const dailyInterestLocked = editor.record?.status === 'Paid';

  async function loadData() {
    try {
      setLoading(true);
      const [loanResponse, customerResponse] = await Promise.all([getLoans(token), getCustomers(token)]);
      setLoans(loanResponse);
      setCustomers(customerResponse);
    } catch (exception) {
      setError(exception instanceof Error ? exception.message : 'Não foi possível carregar os empréstimos.');
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    loadData();
  }, [token]);

  useEffect(() => {
    if (receipt) return () => discardPickedReceipt(receipt);
  }, [receipt]);

  async function handleSave() {
    if (saving) return;
    setError('');
    if (!selectedCustomer) {
      setError('Selecione um cliente.');
      return;
    }

    const dailyInterestCents = lateDailyInterestAmount.trim() ? parseMoneyCents(lateDailyInterestAmount) : 0;
    if (dailyInterestCents === null) {
      setError('Informe um valor por dia de atraso em reais, com até duas casas decimais.');
      return;
    }

    try {
      setSaving(true);
      await saveLoan(token, {
        customerId: selectedCustomer.id,
        principalAmount: (parseMoneyCents(principalAmount) ?? 0) / 100,
        dueDay: Number(dueDay),
        monthlyInterestRatePercent: parseNumber(monthlyInterest),
        lateDailyInterestAmount: dailyInterestCents / 100,
        notes,
      }, editor.record?.id);
      editor.close();
      await loadData();
    } catch (exception) {
      setError(exception instanceof Error ? exception.message : 'Não foi possível cadastrar o empréstimo.');
    } finally {
      setSaving(false);
    }
  }

  function openPayment(loan: Loan, type: LoanPaymentType) {
    setPaymentError('');
    setPendingPayment({ loan, type, requestId: randomUUID() });
  }

  function closePayment() {
    setPendingPayment(null);
    setReceipt(null);
  }

  async function chooseReceipt() {
    setPaymentError('');
    setPickingReceipt(true);
    try {
      const result = await getDocumentAsync({ type: RECEIPT_TYPES, copyToCacheDirectory: true, base64: false });
      if (result.canceled || !result.assets[0]) return;

      const file = result.assets[0];
      if (file.size !== undefined && (file.size === 0 || file.size > MAX_RECEIPT_BYTES)) {
        discardPickedReceipt(file);
        setPaymentError('Escolha um comprovante de até 5 MB.');
        return;
      }

      setReceipt(file);
    } catch {
      setPaymentError('Não foi possível selecionar o comprovante.');
    } finally {
      setPickingReceipt(false);
    }
  }

  async function handlePayment() {
    if (!pendingPayment || savingPayment || pickingReceipt) return;

    const { loan, type, requestId } = pendingPayment;
    setPaymentError('');
    setSavingPayment(true);
    try {
      const updatedLoan = await registerLoanPayment(token, loan.id, type, requestId, receipt);
      setLoans((current) => current.map((item) => item.id === updatedLoan.id ? updatedLoan : item));
      setExpandedLoanId(updatedLoan.id);
      closePayment();
    } catch (exception) {
      setPaymentError(exception instanceof Error ? exception.message : 'Não foi possível registrar o pagamento.');
    } finally {
      setSavingPayment(false);
    }
  }

  async function handleDownload(loanId: string, payment: LoanPayment) {
    if (!payment.receiptName || downloadingPaymentId) return;

    setDownloadError(null);
    setDownloadingPaymentId(payment.id);
    try {
      await downloadLoanPaymentReceipt(token, loanId, payment.id, payment.receiptName);
    } catch {
      setDownloadError({ paymentId: payment.id, message: 'Não foi possível baixar o comprovante.' });
    } finally {
      setDownloadingPaymentId('');
    }
  }

  return (
    <View className="flex-1 bg-background">
      <ScreenHeader
        title="Empréstimos"
        onBack={() => navigation.goBack()}
        actions={<FormToggle label="Novo empréstimo" open={editor.open} onPress={editor.toggle} disabled={saving} />}
      />

      <ScrollView ref={editor.scrollRef} className="flex-1" contentContainerStyle={{ padding: 20 }} keyboardShouldPersistTaps="handled">
        <View className="mx-auto w-full max-w-2xl">
          {editor.open ? (
            <Card className="mb-5 p-5">
              <Text className="mb-4 text-[18px] font-extrabold text-foreground">{editor.record ? 'Editar empréstimo' : 'Novo empréstimo'}</Text>
              {termsLocked ? <Text className="mb-3 text-sm text-muted">{dailyInterestLocked ? 'Empréstimo finalizado. A observação pode ser atualizada.' : 'Já há pagamentos neste empréstimo. Você pode corrigir os juros diários em reais e a observação.'}</Text> : null}

              <FieldLabel>Cliente</FieldLabel>
              <Pressable
                accessibilityLabel="Cliente"
                accessibilityRole="button"
                accessibilityState={{ expanded: pickerOpen, disabled: termsLocked }}
                disabled={termsLocked}
                className={`${fieldControl} mb-3 flex-row items-center justify-between gap-2 px-3.5 py-3`}
                onPress={() => setPickerOpen((current) => !current)}
              >
                <Text className={`min-w-0 flex-1 ${selectedCustomer ? 'text-foreground' : 'text-muted'}`}>{selectedCustomer?.name ?? 'Selecione um cliente'}</Text>
                <ChevronDown color={colors.muted} size={18} />
              </Pressable>

              {pickerOpen ? (
                <View className="mb-4 rounded-xl border border-border bg-surface p-2">
                  {customers.length === 0 ? <Text className="p-3 text-[13px] text-muted">Cadastre um cliente primeiro.</Text> : null}
                  {customers.map((customer) => (
                    <Pressable accessibilityRole="button" className="min-h-[44px] justify-center rounded-lg px-3 py-3 pressed:bg-selected" key={customer.id} onPress={() => { setSelectedCustomer(customer); setPickerOpen(false); }}>
                      <Text className="text-[14px] font-semibold text-foreground">{customer.name}</Text>
                    </Pressable>
                  ))}
                </View>
              ) : null}

              <FieldLabel>Valor do empréstimo</FieldLabel>
              <Input accessibilityLabel="Valor do empréstimo" editable={!termsLocked} className="mb-4" keyboardType="decimal-pad" onChangeText={setPrincipalAmount} placeholder="Ex.: 1.000,00" value={principalAmount} />

              <View className="flex-row flex-wrap gap-x-3">
                <View className="mb-4 min-w-[140px] flex-1">
                  <FieldLabel>Dia do vencimento</FieldLabel>
                  <Input accessibilityLabel="Dia do vencimento" editable={!termsLocked} keyboardType="number-pad" onChangeText={setDueDay} placeholder="Ex.: 10" value={dueDay} />
                </View>
                <View className="mb-4 min-w-[140px] flex-1">
                  <FieldLabel>Juros mensais (%)</FieldLabel>
                  <Input accessibilityLabel="Juros mensais (%)" editable={!termsLocked} keyboardType="decimal-pad" onChangeText={setMonthlyInterest} placeholder="Ex.: 10" value={monthlyInterest} />
                </View>
              </View>

              <FieldLabel>Juros por atraso ao dia (R$)</FieldLabel>
              <Input accessibilityLabel="Juros por atraso ao dia (R$)" editable={!dailyInterestLocked} className="mb-2" keyboardType="decimal-pad" onChangeText={setLateDailyInterestAmount} placeholder="Ex.: 10,00" value={lateDailyInterestAmount} />
              <Text className="mb-4 text-[12px] leading-5 text-muted">Valor fixo somado a cada dia após o vencimento. Ex.: R$ 140,00 com R$ 10,00 por dia passa a R$ 150,00 no primeiro dia de atraso e R$ 160,00 no segundo.</Text>
              {editor.record && !dailyInterestLocked ? <Text className="mb-4 text-[12px] leading-5 text-muted">Ao salvar, o novo valor será aplicado a todos os dias de atraso desde o vencimento atual. Pagamentos anteriores serão preservados e a alteração ficará no histórico.</Text> : null}

              <FieldLabel>Observações (opcional)</FieldLabel>
              <Input accessibilityLabel="Observações do empréstimo" className="mb-4" maxLength={500} multiline
                onChangeText={setNotes} placeholder="Detalhes do empréstimo" textAlignVertical="top" value={notes} />

              {error ? <Text className="mb-3 text-[13px] text-destructive">{error}</Text> : null}
              <Button disabled={saving} onPress={handleSave}>
                <ButtonText>{saving ? 'Salvando...' : editor.record ? 'Salvar alterações' : 'Cadastrar empréstimo'}</ButtonText>
              </Button>
            </Card>
          ) : null}

          <View className="mb-4 flex-row items-center justify-between">
            <View className="flex-row items-center">

              <Text className="text-[16px] font-bold text-foreground">Empréstimos cadastrados</Text>
            </View>
            <Text className="text-[13px] font-bold text-muted">{loans.length}</Text>
          </View>

          {!editor.open && error ? <Text className="mb-3 text-[13px] text-destructive">{error}</Text> : null}
          {loading ? <ActivityIndicator color={colors.primary} size="large" /> : null}
          {!loading && loans.length === 0 ? (
            <Card className="items-center p-8">
              <HandCoins color={colors.muted} size={28} strokeWidth={1.5} />
              <Text className="mt-3 text-[15px] font-bold text-foreground">Nenhum empréstimo ainda</Text>
              <Text className="mt-1 text-center text-[13px] leading-5 text-muted">Use o botão + para cadastrar o primeiro empréstimo.</Text>
            </Card>
          ) : null}

          {!loading ? loans.map((loan) => {
            const paid = loan.status === 'Paid';
            const payments = loan.payments ?? [];
            const fullPayment = payments.find((payment) => payment.type === 'Full');
            return (
              <Card className="mb-3 p-4" key={loan.id}>
                <Pressable onPress={() => setExpandedLoanId((current) => current === loan.id ? '' : loan.id)}>
                  <View className="flex-row items-start justify-between">
                    <View className="flex-1 pr-3">
                      <Text className="text-[16px] font-extrabold text-foreground">{loan.customerName}</Text>
                      <Text className="mt-1 text-[12px] text-muted">Vencimento: {formatDate(loan.dueDate)}{loan.daysLate > 0 ? ` · ${loan.daysLate} ${loan.daysLate === 1 ? 'dia' : 'dias'} em atraso` : ''}</Text>
                    </View>
                    <View className="flex-row items-center gap-2">
                      <View className={`rounded-full px-2.5 py-1 ${paid ? 'bg-primary' : loan.daysLate > 0 ? 'bg-destructive/10' : 'bg-selected'}`}>
                        <Text className={`text-[11px] font-bold ${paid ? 'text-primary-foreground' : loan.daysLate > 0 ? 'text-destructive' : 'text-selected-foreground'}`}>{paid ? 'Pago' : loan.daysLate > 0 ? 'Atrasado' : 'Em dia'}</Text>
                      </View>
                      {expandedLoanId === loan.id ? <ChevronUp color={colors.muted} size={18} /> : <ChevronDown color={colors.muted} size={18} />}
                    </View>
                  </View>
                </Pressable>

                <View className="my-4 flex-row gap-3 border-y border-border py-3">
                  <View className="flex-1">
                    <Text className="text-[11px] text-muted">Principal</Text>
                    <Text className="mt-1 text-[15px] font-extrabold text-foreground">{formatCurrency(loan.principalAmount)}</Text>
                  </View>
                  <View className="flex-1">
                    <Text className="text-[11px] text-muted">{paid ? 'Juros pagos na quitação' : 'Juros a pagar'}</Text>
                    <Text className="mt-1 text-[15px] font-extrabold text-foreground">{formatCurrency(loan.interestDue)}</Text>
                  </View>
                  <View className="flex-1">
                    <Text className="text-[11px] text-muted">Total</Text>
                    <Text className="mt-1 text-[15px] font-extrabold text-foreground">{formatCurrency(loan.totalDue)}</Text>
                  </View>
                </View>

                <Text className="mb-2 text-[12px] text-muted">Juros mensais: {loan.monthlyInterestRatePercent.toLocaleString('pt-BR')}% · Diário: {formatCurrency(loan.lateDailyInterestAmount)}</Text>
                {!paid && loan.daysLate > 0 ? <Text className="mb-3 text-[12px] text-muted">Atraso acumulado: {loan.daysLate} × {formatCurrency(loan.lateDailyInterestAmount)} = {formatCurrency(loan.daysLate * loan.lateDailyInterestAmount)}</Text> : null}
                {loan.notes ? <Text className="mb-4 text-sm text-muted">{loan.notes}</Text> : null}
                {expandedLoanId === loan.id ? (
                  <View className="mb-4 rounded-xl border border-border bg-background p-4">
                    <View className="mb-3 flex-row items-center">
                      <History color={colors.selectedForeground} size={18} strokeWidth={1.8} />
                      <Text className="ml-2 text-[14px] font-extrabold text-foreground">Pagamentos do empréstimo</Text>
                    </View>
                    {paid && fullPayment ? <Text className="mb-3 text-[13px] font-bold text-success">Empréstimo finalizado em {formatDate(fullPayment.paidAtUtc)}</Text> : null}
                    {payments.length === 0 ? <Text className="text-[12px] text-muted">Nenhum pagamento registrado ainda.</Text> : null}
                    {payments.map((payment) => (
                      <View className="mb-3 border-b border-border pb-3 last:mb-0 last:border-b-0 last:pb-0" key={payment.id ?? `${payment.type}-${payment.paidAtUtc}`}>
                        <View className="flex-row items-start justify-between">
                          <View className="flex-1 pr-3">
                            <Text className="text-[14px] font-bold text-foreground">{payment.type === 'Full' ? 'Empréstimo finalizado' : 'Pagamento somente de juros'}</Text>
                            <Text className="mt-1 text-[12px] text-muted">{formatDate(payment.paidAtUtc)}</Text>
                          </View>
                          <Text className="text-[13px] font-extrabold text-foreground">{formatCurrency(payment.amount)}</Text>
                        </View>
                        <Text className="mt-2 text-[11px] text-muted">Juros: {formatCurrency(payment.interestAmount)} · Principal: {formatCurrency(payment.principalAmount)}</Text>
                        {payment.receiptName ? (
                          <Pressable accessibilityRole="button" className="mt-2 flex-row items-center gap-2 py-1" disabled={!!downloadingPaymentId} onPress={() => handleDownload(loan.id, payment)}>
                            <Download color={colors.selectedForeground} size={16} strokeWidth={1.8} />
                            <Text className="text-[12px] font-bold text-foreground">{downloadingPaymentId === payment.id ? 'Baixando...' : 'Baixar comprovante'}</Text>
                          </Pressable>
                        ) : null}
                        {downloadError?.paymentId === payment.id ? <Text accessibilityLiveRegion="polite" className="mt-1 text-[12px] text-destructive">{downloadError.message}</Text> : null}
                      </View>
                    ))}
                  </View>
                ) : null}

                {!paid ? (
                  <View className="flex-row gap-3">
                    <Button accessibilityRole="button" className="flex-1 flex-row gap-2" disabled={loan.interestDue === 0} onPress={() => openPayment(loan, 'InterestOnly')} variant="outline">
                      <Percent color={colors.foreground} size={16} strokeWidth={1.8} />
                      <ButtonText variant="outline">Pagar juros</ButtonText>
                    </Button>
                    <Button accessibilityRole="button" className="flex-1 flex-row gap-2" onPress={() => openPayment(loan, 'Full')}>
                      <CheckCircle2 color={colors.primaryForeground} size={16} strokeWidth={1.8} />
                      <ButtonText>Finalizar pago</ButtonText>
                    </Button>
                  </View>
                ) : null}
                <RecordActions token={token} kind="Loan" id={loan.id} name={loan.customerName} disabled={saving}
                  onEdit={() => editor.show(loan)}
                  onDeleted={() => {
                    setLoans((items) => items.filter((item) => item.id !== loan.id));
                    if (expandedLoanId === loan.id) setExpandedLoanId('');
                    if (editor.record?.id === loan.id) editor.close();
                  }}
                />
              </Card>
            );
          }) : null}
        </View>
      </ScrollView>

      {pendingPayment ? (
        <Modal animationType="fade" onRequestClose={() => { if (!savingPayment && !pickingReceipt) closePayment(); }} transparent>
          <View className="flex-1 items-center justify-center bg-black/50 p-5">
            <Card className="w-full max-w-md p-5">
              <Text accessibilityRole="header" className="text-[18px] font-extrabold text-foreground">{pendingPayment.type === 'Full' ? 'Finalizar empréstimo' : 'Pagar somente os juros'}</Text>
              <Text className="mb-5 mt-1 text-[14px] text-muted">{pendingPayment.loan.customerName}</Text>
              <Text className="mb-2 text-[18px] font-extrabold text-foreground">{formatCurrency(pendingPayment.type === 'Full' ? pendingPayment.loan.totalDue : pendingPayment.loan.interestDue)}</Text>
              <Text className="mb-4 text-[12px] leading-5 text-muted">{pendingPayment.type === 'Full'
                ? 'Quitação do valor emprestado, dos juros mensais e dos diários acumulados.'
                : 'Inclui os juros mensais e todos os diários acumulados. O mês fica acertado e o valor emprestado continua em aberto. Os juros mensais voltam no próximo mês, com diários se houver atraso após o novo vencimento.'}</Text>

              <Text className="mb-1 font-bold text-foreground">Comprovante de pagamento (opcional)</Text>
              <Text className="mb-3 text-[12px] text-muted">PDF, JPG ou PNG de até 5 MB.</Text>
              {receipt ? (
                <View className="mb-3 flex-row items-center gap-2 rounded-xl border border-border bg-input px-3 py-2">
                  <Paperclip color={colors.muted} size={16} strokeWidth={1.8} />
                  <Text className="flex-1 text-[13px] text-foreground" numberOfLines={2}>{receipt.name}</Text>
                  <Pressable accessibilityLabel="Remover comprovante" accessibilityRole="button" className="p-2" disabled={savingPayment || pickingReceipt} onPress={() => { setReceipt(null); setPaymentError(''); }}>
                    <X color={colors.muted} size={18} strokeWidth={1.8} />
                  </Pressable>
                </View>
              ) : null}
              <Button accessibilityRole="button" className="mb-4 flex-row gap-2" disabled={savingPayment || pickingReceipt} onPress={chooseReceipt} variant="outline">
                <Paperclip color={colors.muted} size={16} strokeWidth={1.8} />
                <ButtonText variant="outline">{pickingReceipt ? 'Selecionando...' : receipt ? 'Trocar arquivo' : 'Selecionar arquivo'}</ButtonText>
              </Button>

              {paymentError ? <Text accessibilityLiveRegion="polite" className="mb-3 text-[13px] text-destructive">{paymentError}</Text> : null}
              <View className="flex-row gap-3">
                <Button accessibilityRole="button" className="flex-1" disabled={savingPayment || pickingReceipt} onPress={closePayment} variant="outline">
                  <ButtonText variant="outline">Cancelar</ButtonText>
                </Button>
                <Button accessibilityRole="button" className="flex-1" disabled={savingPayment || pickingReceipt} onPress={handlePayment}>
                  <ButtonText>{savingPayment ? 'Salvando...' : 'Confirmar'}</ButtonText>
                </Button>
              </View>
            </Card>
          </View>
        </Modal>
      ) : null}
    </View>
  );
}
